using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RpdFos.Core.Data;
using RpdFos.Core.Data.Entities;
using RpdFos.Core.Documents;
using RpdFos.Core.DocumentTypes;

namespace RpdFos.Core.Printing;

/// <summary>
/// Формирование печатной формы документа по его шаблону: DOCX-шаблон оформления и сопоставление закладок —
/// из шаблона документа, подписанты — по его листу согласования, содержимое — из документа; PDF — конвертацией
/// сформированного DOCX (FR-GEN-02). Задача ставится в очередь (<see cref="Queue"/>) и выполняется в фоне
/// (<see cref="RunAsync"/>, FR-GEN-04): статус и отчёт — в generation_tasks, файл — в хранилище и generated_files
/// со сроком хранения (FR-GEN-06). Сохраняет вызывающий.
/// </summary>
public sealed partial class DocumentPrinting(
    AppDbContext db, DocumentTypeRegistry registry, SignatoryResolution signatories, GeneratedFileStore store,
    IPdfConverter converter, IOptions<GenerationSettings> settings, TimeProvider clock)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    // Рисунки, на которые ссылается содержимое: файлы читаются из базы разом, размер в точках — из самого файла (этап 7, B4а).
    private async Task<Dictionary<Guid, ImageInfo>> ImagesAsync(string payload, CancellationToken ct)
    {
        var result = new Dictionary<Guid, ImageInfo>();
        var ids = DocumentImages.IdsIn(System.Text.Json.Nodes.JsonNode.Parse(payload));
        if (ids.Count == 0) return result;
        foreach (var file in await db.UploadedFiles.AsNoTracking()
                     .Where(f => ids.Contains(f.Id) && f.FileType == UploadedFileTypes.Image)
                     .Select(f => new { f.Id, f.Content }).ToListAsync(ct))
            if (file.Content is not null && ImageFiles.Inspect(file.Content).Image is { } info) result[file.Id] = info;
        return result;
    }

    /// <summary>Новая задача формирования в статусе «в очереди».</summary>
    public GenerationTask Queue(Document document, string format, Guid requestedBy) =>
        db.GenerationTasks.Add(new GenerationTask
        {
            DocumentId = document.Id, Format = format, Status = GenerationStatuses.Queued, RequestedBy = requestedBy,
            CreatedAt = clock.GetUtcNow()
        }).Entity;

    /// <summary>
    /// Выполнение задачи: DOCX, для PDF — конвертация; файл — в хранилище. Ошибка конвертера или шаблона
    /// завершает задачу со статусом failed и причиной — без исключения наружу.
    /// </summary>
    public async Task RunAsync(GenerationTask task, CancellationToken ct = default)
    {
        var document = await db.Documents.AsNoTracking().SingleAsync(d => d.Id == task.DocumentId, ct);
        var template = await db.DocumentTemplates.IgnoreQueryFilters().SingleAsync(t => t.Id == document.TemplateId, ct);
        var content = template.PrintTemplateFileId is Guid fileId
            ? await db.UploadedFiles.Where(f => f.Id == fileId).Select(f => f.Content).SingleOrDefaultAsync(ct)
            : null;
        if (content is null || template.PrintMapping is null)
        {
            Fail(task, "У шаблона документа нет DOCX-шаблона оформления.");
            return;
        }

        var facts = (await DisciplineFacts.LoadAsync(db, document.DisciplineId, ct))!;
        var schema = JsonDocument.Parse(template.Schema).RootElement;
        var seats = PrintMappingJson.ReadSignatures(template.SignaturesConfig);
        var payload = JsonDocument.Parse(document.Payload).RootElement;
        // Не предусмотренное — по трудоёмкости документа: раздел, скрытый исправлением, печатается заглушкой.
        var context = new PrintContext(payload, schema, registry.FindSchema, facts,
            await signatories.ResolveAsync(seats, document.DisciplineId, ct), Year(document),
            DocumentMetadata.Hidden(schema, DocumentSemesters.Of(payload, facts), registry.FindSchema),
            await ImagesAsync(document.Payload, ct));
        var result = DocxGenerator.Generate(content, PrintMappingJson.ReadMapping(template.PrintMapping), context);
        task.Report = JsonSerializer.Serialize(result.Report, Json);

        var bytes = result.Content;
        if (task.Format == GenerationFormats.Pdf)
            try
            {
                bytes = await converter.ConvertAsync(result.Content, ct);
            }
            catch (PdfConversionException e)
            {
                Fail(task, e.Message);
                return;
            }
        else if (result.Toc is { Lines.Count: > 0 } toc)
        {
            (bytes, var warning) = await NumberPagesAsync(result.Content, toc, ct);
            if (warning is not null)
                task.Report = JsonSerializer.Serialize(result.Report with { Warnings = [.. result.Report.Warnings, warning] }, Json);
        }

        var now = clock.GetUtcNow();
        var file = new GeneratedFile
        {
            GenerationTaskId = task.Id, Format = task.Format, SizeBytes = bytes.Length,
            FileName = FileName(document, facts.Discipline.Name, Period(document), task.Format), CreatedAt = now,
            ExpiresAt = now.AddDays(settings.Value.RetentionDays)
        };
        file.StoragePath = await store.SaveAsync(file.Id, task.Format, bytes, now, ct);
        db.GeneratedFiles.Add(file);
        task.Status = GenerationStatuses.Succeeded;
        task.CompletedAt = clock.GetUtcNow();
    }

    /// <summary>
    /// Номера страниц оглавления в DOCX — по вёрстке PDF (этап 8, A13): Word сам PAGEREF при открытии не вычисляет. Конвертер
    /// недоступен или не ответил — DOCX выдаётся всё равно, с предупреждением: номера подставит Word.
    /// </summary>
    private async Task<(byte[] Content, string? Warning)> NumberPagesAsync(byte[] docx, DocumentToc toc, CancellationToken ct)
    {
        IReadOnlyList<int?> pages = new int?[toc.Lines.Count];
        string? reason = null;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(settings.Value.NumberingTimeoutSeconds));
        try
        {
            pages = DocxToc.Pages(toc, await converter.HeadingsAsync(await converter.ConvertAsync(docx, limit.Token), limit.Token));
        }
        catch (PdfConversionException e)
        {
            reason = e.Message;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            reason = "Конвертер PDF не ответил вовремя";
        }
        var state = pages.All(p => p is null) ? "не проставлены" : "проставлены не все";
        var warning = !pages.Contains(null) ? null
            : $"Номера страниц в оглавлении {state} ({reason ?? "у части заголовков нет закладок в PDF"}). Word предложит обновить поля, когда файл откроют, — ответьте «Да».";
        return (DocxToc.ForWord(docx, toc, pages), warning);
    }

    public static PrintReport ReadReport(string? json) =>
        json is null ? new PrintReport([], []) : JsonSerializer.Deserialize<PrintReport>(json, Json) ?? new PrintReport([], []);

    private void Fail(GenerationTask task, string message)
    {
        task.Status = GenerationStatuses.Failed;
        task.ErrorMessage = message;
        task.CompletedAt = clock.GetUtcNow();
    }

    // Год документа — год утверждения, до него — год создания: перепечатка не меняет год на титуле.
    private static int Year(Document document) => (document.ApprovedAt ?? document.CreatedAt).Year;

    /// <summary>
    /// Период в имени файла — учебный год из титула документа («2026/2027» → «2026-2027», ЛР Т4); его нет — год
    /// документа. Отступление от FR-GEN-03 («Тип_Дисциплина_Год»): по одному году не отличить РПД разных наборов.
    /// </summary>
    public static string Period(Document document)
    {
        using var payload = JsonDocument.Parse(document.Payload);
        return payload.RootElement is { ValueKind: JsonValueKind.Object } root &&
               root.TryGetProperty("title_page", out var title) && title.ValueKind == JsonValueKind.Object &&
               title.TryGetProperty("academic_year", out var value) && value.ValueKind == JsonValueKind.String &&
               AcademicYear().Match(value.GetString()!) is { Success: true } m
            ? $"{m.Groups[1].Value}-{m.Groups[2].Value}"
            : Year(document).ToString();
    }

    /// <summary>Имя файла «Тип_Дисциплина_Период»: «РПД_Программирование_2026-2027.docx».</summary>
    public static string FileName(Document document, string discipline, string period, string extension)
    {
        var type = document.Type == TemplateTypes.Fos ? "ФОС" : "РПД";
        var name = Spaces().Replace(InvalidChars().Replace(discipline, ""), " ").Trim();
        return $"{type}_{name}_{period}.{extension}";
    }

    [GeneratedRegex(@"^\s*(\d{4})\s*/\s*(\d{4})\s*$")]
    private static partial Regex AcademicYear();

    [GeneratedRegex(@"[\\/:*?""<>|\x00-\x1F]")]
    private static partial Regex InvalidChars();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}

/// <summary>
/// Фоновая задача формирования (очередь generation): «в очереди» → «выполняется» → «готово» или «ошибка».
/// Без зависимости от Hangfire: очередь и запуск задаёт хост. Итог — «Печатная форма готова» или «не сформирована» —
/// получает тот, кто запустил формирование (этап 7, A3, FR-GEN-04): уведомление сохраняется вместе с завершением задачи.
/// </summary>
public sealed class GenerationJob(AppDbContext db, DocumentPrinting printing, DocumentNotifications notifications, TimeProvider clock)
{
    public const string InterruptedMessage = "Прервано перезапуском сервера — повторите";

    public async Task RunAsync(Guid taskId, CancellationToken ct)
    {
        var task = await db.GenerationTasks.SingleAsync(t => t.Id == taskId, ct);
        if (task.Status != GenerationStatuses.Queued) return; // уже выполнена — повторный запуск ничего не делает
        task.Status = GenerationStatuses.Running;
        await db.SaveChangesAsync(ct);

        var saveToken = ct;
        try
        {
            await printing.RunAsync(task, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Остановка хоста: закрываем задачу ошибкой, чтобы она не осталась в running и Hangfire не перезапускал её.
            db.ChangeTracker.Clear();
            task = await db.GenerationTasks.SingleAsync(t => t.Id == taskId, CancellationToken.None);
            task.Status = GenerationStatuses.Failed;
            task.ErrorMessage = InterruptedMessage;
            task.CompletedAt = clock.GetUtcNow();
            saveToken = CancellationToken.None;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Причина — пользователю в статусе задачи; без неё задача навсегда осталась бы «выполняется».
            db.ChangeTracker.Clear();
            task = await db.GenerationTasks.SingleAsync(t => t.Id == taskId, ct);
            task.Status = GenerationStatuses.Failed;
            task.ErrorMessage = $"Документ не сформирован: {e.Message}";
            task.CompletedAt = clock.GetUtcNow();
        }
        // Итог ложится в то же сохранение, что и завершение задачи: файл и уведомление о нём появляются вместе. Задача
        // выше уже стала «готово» или «ошибка» — любым путём, в том числе после исключения.
        await notifications.PrintFinishedAsync(task, task.CompletedAt ?? clock.GetUtcNow(), saveToken);
        await db.SaveChangesAsync(saveToken);
    }
}

/// <summary>Регулярная очистка (FR-GEN-06): файлы с истёкшим сроком хранения удаляются с диска и из generated_files.</summary>
public sealed class GeneratedFilesCleanup(
    AppDbContext db, GeneratedFileStore store, TimeProvider clock, ILogger<GeneratedFilesCleanup> log)
{
    public async Task<int> RunAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var expired = await db.GeneratedFiles.Where(f => f.ExpiresAt <= now).ToListAsync(ct);
        var removed = 0;
        foreach (var file in expired)
        {
            try
            {
                store.Delete(file.StoragePath);
                db.GeneratedFiles.Remove(file);
                removed++;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // Сбой на одном файле не роняет очистку остальных; запись остаётся, чтобы повторить удаление в следующий раз.
                log.LogWarning(e, "Не удалось удалить просроченный файл {FileId} ({StoragePath})", file.Id, file.StoragePath);
            }
        }
        if (removed > 0) await db.SaveChangesAsync(ct);
        return removed;
    }
}
