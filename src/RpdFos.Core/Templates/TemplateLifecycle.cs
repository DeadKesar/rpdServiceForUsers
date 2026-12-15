using Microsoft.EntityFrameworkCore;
using RpdFos.Core.Data;
using RpdFos.Core.Data.Entities;
using RpdFos.Core.DocumentTypes;

namespace RpdFos.Core.Templates;

/// <summary>
/// Переходы шаблона, которым нужна база: проверка с содержимым файла оформления, публикация с архивированием
/// прежней редакции, новая редакция. Правила переходов — <see cref="TemplateTransitions"/>.
/// </summary>
public sealed class TemplateLifecycle(AppDbContext db, DocumentTypeRegistry registry, TimeProvider clock)
{
    public async Task<TemplateInspection> InspectAsync(DocumentTemplate template, CancellationToken ct = default)
    {
        var content = template.PrintTemplateFileId is Guid fileId
            ? await db.UploadedFiles.Where(f => f.Id == fileId).Select(f => f.Content).SingleAsync(ct)
            : null;
        return TemplateCheck.Inspect(template, content, registry);
    }

    /// <summary>
    /// Публикует шаблон, если проверка прошла, и архивирует прежнюю опубликованную редакцию той же линии.
    /// Возвращает ошибки проверки; пустой список — опубликован.
    /// </summary>
    public async Task<IReadOnlyList<string>> PublishAsync(DocumentTemplate template, Guid by, CancellationToken ct = default)
    {
        var inspection = await InspectAsync(template, ct);
        if (!inspection.CanPublish) return inspection.Errors;

        // Опубликованная редакция в линии — одна (частичный уникальный индекс): прежняя уходит в архив
        // отдельным сохранением раньше, чем публикуется новая. Порядок команд одного сохранения EF не гарантирует.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var previous = await db.DocumentTemplates.SingleOrDefaultAsync(t =>
            t.LineageId == template.LineageId && t.Id != template.Id && t.Status == TemplateStatuses.Published, ct);
        if (previous is not null)
        {
            previous.Archive();
            db.AuditLog.Add(AuditLogEntry.ForTemplate(previous, AuditEvents.TemplateArchived, by, clock.GetUtcNow()));
            await db.SaveChangesAsync(ct);
        }

        template.Publish(clock.GetUtcNow());
        db.AuditLog.Add(AuditLogEntry.ForTemplate(template, AuditEvents.TemplatePublished, by, clock.GetUtcNow()));
        await db.SaveChangesAsync(ct);

        // FR-DOC-12: документы прежних редакций линии устарели — в той же транзакции, что и публикация.
        // Версию документа не трогаем: признак ортогонален содержимому, и правка в открытом редакторе
        // не должна упасть с конфликтом версий из-за публикации шаблона.
        // IgnoreQueryFilters здесь нельзя: он снимает фильтры со всего запроса, и удалённые документы тоже устарели бы.
        var olderRevisions = db.DocumentTemplates
            .Where(t => t.LineageId == template.LineageId && t.Revision < template.Revision).Select(t => t.Id);
        await db.Documents.Where(d => olderRevisions.Contains(d.TemplateId) && !d.IsOutdated && !d.IsDeleted)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.IsOutdated, true), ct);

        await tx.CommitAsync(ct);
        return [];
    }

    /// <summary>Есть ли в линии редакций неопубликованная редакция — вторую параллельно не создаём.</summary>
    public Task<bool> HasRevisionInWorkAsync(Guid lineageId, CancellationToken ct = default) =>
        db.DocumentTemplates.AnyAsync(t => t.LineageId == lineageId &&
            (t.Status == TemplateStatuses.Empty || t.Status == TemplateStatuses.Draft || t.Status == TemplateStatuses.SavedDraft), ct);

    /// <summary>Новая редакция опубликованного шаблона; номер — следующий в линии, удалённые тоже занимают номер.</summary>
    public async Task<DocumentTemplate> CreateRevisionAsync(DocumentTemplate published, Guid createdBy, CancellationToken ct = default)
    {
        var last = await db.DocumentTemplates.IgnoreQueryFilters()
            .Where(t => t.LineageId == published.LineageId).MaxAsync(t => t.Revision, ct);
        var revision = published.CreateRevision(last + 1, createdBy);
        // Только новая редакция ФОС получает распределение по паспорту. Снимок основы нужен прежним документам.
        if (published.Type == TemplateTypes.Fos &&
            System.Text.Json.Nodes.JsonNode.Parse(published.Schema)?["$id"]?.GetValue<string>() == "https://stankin.ru/schemas/fos/v1.json")
            revision.Schema = registry.Get(DocumentTypeRegistry.Fos).SchemaJson;
        db.DocumentTemplates.Add(revision);
        db.AuditLog.Add(AuditLogEntry.ForTemplate(revision, AuditEvents.TemplateRevisionCreated, createdBy, clock.GetUtcNow()));
        await db.SaveChangesAsync(ct);
        return revision;
    }
}
