using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using RpdFos.Core.Data;
using RpdFos.Core.Data.Entities;
using RpdFos.Core.Directory;

namespace RpdFos.Core.Documents;

/// <summary>
/// Уведомления о событиях документа в интерфейсе (FR-REV-08, этап 6.1, C3). У каждого события свои получатели: автор,
/// все действующие методисты или согласующие. Тому, кто совершил действие, уведомление не создаётся — кроме итога
/// печати (этап 7, A3): он идёт тому, кто запустил формирование.
/// <para>
/// Уведомления только добавляются в контекст: сохраняет вызывающий — тем же сохранением, что и событие, поэтому
/// событие и уведомление о нём появляются вместе или не появляются совсем. Время уведомления — время события (для смены
/// статуса это время записи в истории), и несколько уведомлений одного получателя из одного сохранения стоят в порядке
/// событий.
/// </para>
/// Готовая фраза — в <c>payload.text</c>, её первое предложение — в <c>payload.subject</c> (тема письма, этап 7, A4),
/// рядом параметры события для интерфейса: <c>title</c> (название документа),
/// <c>discipline_code</c>, <c>discipline</c>, <c>by</c> (кто совершил действие), <c>comment</c>, <c>remarks</c>
/// (число замечаний), <c>seats</c> (места согласования), <c>approval</c> (чем кончился приём); у печати — <c>format</c>,
/// <c>task_id</c> и <c>reason</c> (причина сбоя), у замены согласующего — <c>signatory</c> (новый согласующий), у
/// напоминаний о доработке (этап 7, A6) — <c>document_id</c>, <c>since</c> (с какого момента документ на доработке),
/// <c>deadline</c> (срок), <c>days</c> (срок доработки в днях) и <c>author</c>; у принудительной смены статуса (этап 7, A8) —
/// <c>from</c> и <c>to</c> (статусы); у передачи документа (этап 7, A9) — <c>new_author</c> (прежнему автору) и
/// <c>previous_author</c> (новому), причина — в <c>comment</c>. Уведомления о закреплении дисциплин (этап 7, A10) не о документе:
/// в них нет <c>title</c> и ссылки, есть <c>plan</c> и <c>disciplines</c> (код и название). В фразах нет родовых форм («Принят»,
/// «Согласующий: …»): пол автора и методиста системе неизвестен.
/// </summary>
public sealed class DocumentNotifications(AppDbContext db, DirectoryAccounts directory)
{
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Исход приёма для автора (<c>payload.approval</c>).</summary>
    public const string ApprovalStarted = "started", ApprovalAwaitingAssignment = "awaiting_assignment",
        ApprovalNotRequired = "not_required";

    /// <summary>Методистам: автор отправил документ на проверку; <paramref name="again"/> — повторно, с доработки.</summary>
    public async Task SubmittedAsync(Document document, Guid by, bool again, DateTimeOffset at, CancellationToken ct = default)
    {
        var to = Others(await directory.ActiveHoldersOfAsync(AppRoles.Methodist, ct), by);
        if (to.Count == 0) return;
        var who = await NameAsync(by, ct);
        await AddAsync(NotificationEvents.Submitted, document, to, at,
            Text($"{(again ? "Повторно отправлен" : "Отправлен")} на проверку: {document.Title}", $"Автор: {who}"),
            new JsonObject { ["by"] = who }, ct);
    }

    /// <summary>Автору: методист взял документ на проверку из его статуса, <paramref name="reason"/> — причина.</summary>
    public async Task TakenForReviewAsync(Document document, Guid by, string reason, DateTimeOffset at, CancellationToken ct = default)
    {
        var to = Others([document.AuthorId], by);
        if (to.Count == 0) return;
        var who = await NameAsync(by, ct);
        await AddAsync(NotificationEvents.TakenForReview, document, to, at,
            Text($"Взят на проверку методистом {who}: {document.Title}", $"Причина: {reason}"),
            new JsonObject { ["by"] = who, ["comment"] = reason }, ct);
    }

    /// <summary>Автору: документ возвращён на доработку; <paramref name="comment"/> — общий комментарий методиста, если он есть.</summary>
    public async Task ReturnedForReworkAsync(
        Document document, Guid by, int remarks, string? comment, DateTimeOffset at, CancellationToken ct = default)
    {
        var to = Others([document.AuthorId], by);
        if (to.Count == 0) return;
        var who = await NameAsync(by, ct);
        await AddAsync(NotificationEvents.ReturnedForRework, document, to, at,
            Text($"Возвращён на доработку: {document.Title}", $"Замечаний: {remarks}", $"Методист: {who}",
                comment is null ? null : $"Комментарий: {comment}"),
            new JsonObject { ["by"] = who, ["remarks"] = remarks, ["comment"] = comment }, ct);
    }

    /// <summary>Автору: принятый документ вернулся после исправления данных плана; замечания оставлены к разделам.</summary>
    public async Task ReturnedAfterPlanCorrectionAsync(
        Document document, Guid by, int remarks, DateTimeOffset at, CancellationToken ct = default)
    {
        var to = Others([document.AuthorId], by);
        if (to.Count == 0) return;
        var who = await NameAsync(by, ct);
        await AddAsync(NotificationEvents.ReturnedAfterPlanCorrection, document, to, at,
            Text($"Возвращён на доработку после исправления данных учебного плана: {document.Title}", $"Замечаний: {remarks}",
                $"Исправление данных плана: {who}"),
            new JsonObject { ["by"] = who, ["remarks"] = remarks }, ct);
    }

    /// <summary>
    /// Автору: документ принят. В тексте — чем кончился приём: согласование начато, ждёт назначения согласующих или не
    /// нужно (в листе согласования шаблона нет электронных мест, документ уже согласован).
    /// </summary>
    public async Task AcceptedAsync(Document document, Guid by, ApprovalStart start, DateTimeOffset at, CancellationToken ct = default)
    {
        var to = Others([document.AuthorId], by);
        if (to.Count == 0) return;
        var who = await NameAsync(by, ct);
        var (outcome, state) = document.Status == DocumentStatuses.Approved
            ? ("Электронных согласующих в листе согласования нет", ApprovalNotRequired)
            : start.Started
                ? ("Согласование начато", ApprovalStarted)
                : ($"Согласование ждёт назначения согласующих: {string.Join("; ", start.Unassigned)}", ApprovalAwaitingAssignment);
        await AddAsync(NotificationEvents.Accepted, document, to, at,
            Text($"Принят: {document.Title}", outcome, $"Методист: {who}"),
            new JsonObject
            {
                ["by"] = who, ["approval"] = state,
                ["seats"] = state == ApprovalAwaitingAssignment ? JsonSerializer.SerializeToNode(start.Unassigned) : null
            }, ct);
    }

    /// <summary>Автору и методистам: все отметили согласие, документ согласован. <paramref name="by"/> — последний отметивший.</summary>
    public async Task ApprovedAsync(Document document, Guid by, DateTimeOffset at, CancellationToken ct = default)
    {
        var to = Others((await directory.ActiveHoldersOfAsync(AppRoles.Methodist, ct)).Append(document.AuthorId), by);
        if (to.Count == 0) return;
        await AddAsync(NotificationEvents.Approved, document, to, at,
            Text($"Согласован: {document.Title}"), new JsonObject { ["by"] = await NameAsync(by, ct) }, ct);
    }

    /// <summary>
    /// Автору, согласующим последнего круга и остальным методистам: методист вернул согласованный документ на исправление
    /// (этап 7, A8). Согласующие — по строкам согласования документа: строки прошедшего круга остаются в таблице до
    /// нового приёма. В тексте — кто и причина.
    /// </summary>
    public async Task ReturnedForCorrectionAsync(
        Document document, Guid by, string reason, DateTimeOffset at, Func<Guid, Task<bool>> canOpen, CancellationToken ct = default)
    {
        var signatories = await db.DocumentSignatures.AsNoTracking()
            .Where(s => s.DocumentId == document.Id && s.ResolvedUserId != null).Select(s => s.ResolvedUserId!.Value).ToListAsync(ct);
        var linked = Others((await directory.ActiveHoldersOfAsync(AppRoles.Methodist, ct)).Append(document.AuthorId), by).ToList();
        var unlinked = new List<Guid>();
        foreach (var id in Others(signatories, by).Except(linked))
            (await canOpen(id) ? linked : unlinked).Add(id);
        if (linked.Count == 0 && unlinked.Count == 0) return;
        var who = await NameAsync(by, ct);
        var phrase = Text($"Возвращён на исправление: {document.Title}", $"Методист: {who}", $"Причина: {reason}");
        var parameters = new JsonObject { ["by"] = who, ["comment"] = reason, ["document_id"] = document.Id };
        if (linked.Count > 0)
            await AddAsync(NotificationEvents.ReturnedForCorrection, document, linked, at, phrase, parameters, ct);
        if (unlinked.Count > 0)
            await AddAsync(NotificationEvents.ReturnedForCorrection, document, unlinked, at, phrase, parameters, ct, linked: false);
    }

    /// <summary>
    /// Автору и методистам: администратор принудительно сменил статус документа (этап 7, A8; FR-ADM-04) — было, стало,
    /// комментарий. Согласующим не идёт: решать им нечего, а ждавшим отметки о прерванном круге говорит свое событие
    /// (<see cref="ApprovalInterruptedAsync"/>, этап 8, A1).
    /// </summary>
    public async Task StatusForcedAsync(
        Document document, Guid by, string from, string comment, DateTimeOffset at, CancellationToken ct = default)
    {
        var to = Others((await directory.ActiveHoldersOfAsync(AppRoles.Methodist, ct)).Append(document.AuthorId), by);
        if (to.Count == 0) return;
        var who = await NameAsync(by, ct);
        await AddAsync(NotificationEvents.StatusForced, document, to, at,
            Text($"Статус документа изменён принудительно: {document.Title}",
                $"Было: «{DocumentStatuses.Title(from)}», стало: «{DocumentStatuses.Title(document.Status)}»",
                $"Администратор: {who}", $"Комментарий: {comment}"),
            new JsonObject { ["by"] = who, ["comment"] = comment, ["from"] = from, ["to"] = document.Status }, ct);
    }

    /// <summary>
    /// Автору: методист или администратор отправил его согласованный документ в архив (этап 7, A9). Автор, отправивший
    /// документ сам, уведомления не получает. <paramref name="role"/> — роль совершившего (<see cref="AppRoles"/>): в
    /// тексте она названа, чтобы автор понял, кто это.
    /// </summary>
    public async Task ArchivedAsync(Document document, Guid by, string role, DateTimeOffset at, CancellationToken ct = default)
    {
        var to = Others([document.AuthorId], by);
        if (to.Count == 0) return;
        var who = await NameAsync(by, ct);
        await AddAsync(NotificationEvents.Archived, document, to, at,
            Text($"Отправлен в архив: {document.Title}", $"{AppRoles.Title(role)}: {who}"), new JsonObject { ["by"] = who }, ct);
    }

    /// <summary>
    /// Прежнему автору: документ передан другому (этап 7, A9; FR-DOC-15) — кому, кто передал и причина. Ссылка на документ — только
    /// если он прежнему автору всё ещё доступен (<paramref name="linked"/>: он методист, администратор или согласующий
    /// документа): иначе переход по ней дал бы 403 (правило A3). Передавший себя уведомлением не получает.
    /// </summary>
    public async Task TransferredOutAsync(
        Document document, Guid previous, Guid next, Guid by, string role, string reason, bool linked, DateTimeOffset at,
        CancellationToken ct = default)
    {
        var to = Others([previous], by);
        if (to.Count == 0) return;
        var (who, newAuthor) = (await NameAsync(by, ct), await NameAsync(next, ct));
        await AddAsync(NotificationEvents.TransferredOut, document, to, at,
            Text($"Документ передан другому автору: {document.Title}", $"Новый автор: {newAuthor}", $"{AppRoles.Title(role)}: {who}",
                $"Причина: {reason}"),
            new JsonObject { ["by"] = who, ["comment"] = reason, ["new_author"] = newAuthor }, ct, linked);
    }

    /// <summary>
    /// Новому автору: ему передан документ (этап 7, A9; FR-DOC-15) — от кого, кто передал и причина. Назначивший себя автором
    /// (методист с ролью преподавателя) уведомления не получает.
    /// </summary>
    public async Task TransferredInAsync(
        Document document, Guid previous, Guid next, Guid by, string role, string reason, DateTimeOffset at, CancellationToken ct = default)
    {
        var to = Others([next], by);
        if (to.Count == 0) return;
        var (who, oldAuthor) = (await NameAsync(by, ct), await NameAsync(previous, ct));
        await AddAsync(NotificationEvents.TransferredIn, document, to, at,
            Text($"Вам передан документ: {document.Title}", $"Прежний автор: {oldAuthor}", $"{AppRoles.Title(role)}: {who}",
                $"Причина: {reason}"),
            new JsonObject { ["by"] = who, ["comment"] = reason, ["previous_author"] = oldAuthor }, ct);
    }

    // Сколько дисциплин названо в уведомлении о закреплении; остальные — числом.
    private const int ShownDisciplines = 3;

    /// <summary>
    /// Сотруднику: за ним закреплены дисциплины (этап 7, A10; решение 5). Одно уведомление на учебный план действия (обычно
    /// он один), а не на дисциплину: методист закрепляет за кафедрой десятки строк сразу. В тексте — первые три дисциплины,
    /// сколько осталось, план и кто закрепил. Ссылки на документ нет: документа по дисциплине может ещё не быть.
    /// Закрепившему себя уведомления нет.
    /// </summary>
    public async Task DisciplinesAssignedAsync(
        IReadOnlyList<AssignedDiscipline> disciplines, Guid employee, Guid by, string role, DateTimeOffset at,
        CancellationToken ct = default)
    {
        var to = Others([employee], by);
        if (to.Count == 0 || disciplines.Count == 0) return;
        var who = await NameAsync(by, ct);
        foreach (var plan in disciplines.GroupBy(d => d.PlanId))
        {
            var list = plan.ToList();
            var named = string.Join("; ", list.Take(ShownDisciplines).Select(Describe));
            AddWithoutDocument(NotificationEvents.DisciplineAssigned, to, at,
                Text(list.Count == 1 ? "Вам закреплена дисциплина" : $"Вам закреплены дисциплины ({list.Count})",
                    list.Count > ShownDisciplines ? $"{named} и ещё {list.Count - ShownDisciplines}" : named,
                    $"Учебный план: {list[0].PlanTitle}", $"{AppRoles.Title(role)}: {who}"),
                new JsonObject
                {
                    ["by"] = who, ["plan"] = list[0].PlanTitle,
                    ["disciplines"] = new JsonArray(list.Select(d => (JsonNode)new JsonObject { ["code"] = d.Code, ["name"] = d.Name }).ToArray())
                });
        }
    }

    /// <summary>
    /// Сотруднику: закрепление дисциплины снято (этап 7, A10) — документы дисциплины ему больше не открыты. Снявшему
    /// закрепление с себя уведомления нет.
    /// </summary>
    public async Task DisciplineUnassignedAsync(
        AssignedDiscipline discipline, Guid employee, Guid by, string role, DateTimeOffset at, CancellationToken ct = default)
    {
        var to = Others([employee], by);
        if (to.Count == 0) return;
        var who = await NameAsync(by, ct);
        AddWithoutDocument(NotificationEvents.DisciplineUnassigned, to, at,
            Text("Закрепление дисциплины снято", Describe(discipline), $"Учебный план: {discipline.PlanTitle}", $"{AppRoles.Title(role)}: {who}"),
            new JsonObject
            {
                ["by"] = who, ["plan"] = discipline.PlanTitle,
                ["disciplines"] = new JsonArray(new JsonObject { ["code"] = discipline.Code, ["name"] = discipline.Name })
            });
    }

    private static string Describe(AssignedDiscipline d) => $"{d.Code} «{d.Name}»";

    /// <summary>
    /// Методистам: согласующий вернул документ с согласования; в тексте — кто, сколько замечаний к полям он оставил
    /// (этап 7, A2; без замечаний — не упоминается) и комментарий.
    /// </summary>
    public async Task ReturnedFromApprovalAsync(
        Document document, Guid by, string comment, int remarks, DateTimeOffset at, CancellationToken ct = default)
    {
        var to = Others(await directory.ActiveHoldersOfAsync(AppRoles.Methodist, ct), by);
        if (to.Count == 0) return;
        var who = await NameAsync(by, ct);
        await AddAsync(NotificationEvents.ReturnedFromApproval, document, to, at,
            Text($"Возвращён с согласования: {document.Title}", $"Согласующий: {who}",
                remarks > 0 ? $"Замечаний к полям: {remarks}" : null, $"Комментарий: {comment}"),
            new JsonObject { ["by"] = who, ["remarks"] = remarks, ["comment"] = comment }, ct);
    }

    /// <summary>
    /// Согласующим: документ ждёт их отметки. <paramref name="seatsBySignatory"/> — места каждого в листе согласования:
    /// заведующий кафедрой может занимать два, и ему идёт одно уведомление. <paramref name="by"/> запустил круг или
    /// назначил согласующего.
    /// </summary>
    public async Task AwaitingMarkAsync(
        Document document, Guid by, IReadOnlyDictionary<Guid, IReadOnlyList<string>> seatsBySignatory, DateTimeOffset at,
        CancellationToken ct = default)
    {
        var to = Others(seatsBySignatory.Keys, by);
        if (to.Count == 0) return;
        var who = await NameAsync(by, ct);
        foreach (var signatory in to)
        {
            var seats = seatsBySignatory[signatory];
            await AddAsync(NotificationEvents.AwaitingMark, document, [signatory], at,
                Text($"Ждёт вашего согласования: {document.Title}",
                    $"{(seats.Count == 1 ? "Место" : "Места")} в листе согласования: {string.Join("; ", seats)}"),
                new JsonObject { ["by"] = who, ["seats"] = JsonSerializer.SerializeToNode(seats) }, ct);
        }
    }

    /// <summary>
    /// Автору: методист запустил согласование принятого документа вручную — после назначения согласующих (этап 7, A3;
    /// идея этапа 6.1, C3). При приёме, который начинает круг сразу, об этом сообщает «Принят» (<see cref="AcceptedAsync"/>).
    /// </summary>
    public async Task ApprovalStartedAsync(Document document, Guid by, DateTimeOffset at, CancellationToken ct = default)
    {
        var to = Others([document.AuthorId], by);
        if (to.Count == 0) return;
        var who = await NameAsync(by, ct);
        await AddAsync(NotificationEvents.ApprovalStarted, document, to, at,
            Text($"Согласование начато: {document.Title}", $"Методист: {who}"), new JsonObject { ["by"] = who }, ct);
    }

    /// <summary>
    /// Прежнему согласующему: на идущем круге его место занял <paramref name="replacement"/> (FR-REV-13; этап 7, A3, идея
    /// этапа 6.1, C3). Документ ушёл из его очереди и, если других мест в нём у него нет, стал недоступен: непрочитанное
    /// «ждёт вашего согласования» по этому документу отмечается прочитанным, а «Согласующий заменён» идёт без ссылки —
    /// переход по ней дал бы 403. Осталось другое место (<paramref name="keepsAccess"/>) — документ ему доступен и всё ещё
    /// ждёт его отметки: прежнее уведомление остаётся, ссылка есть.
    /// </summary>
    /// <param name="seat">Название места в листе согласования, которое он потерял.</param>
    public async Task SignatoryReplacedAsync(
        Document document, Guid replaced, Guid replacement, string seat, bool keepsAccess, Guid by, DateTimeOffset at,
        CancellationToken ct = default)
    {
        if (!keepsAccess)
            foreach (var waiting in await db.Notifications.Where(n => n.RecipientId == replaced && n.DocumentId == document.Id &&
                             n.EventType == NotificationEvents.AwaitingMark && n.ReadAt == null).ToListAsync(ct))
                waiting.ReadAt = at;

        // Сам себя заменивший о замене знает — отмечать прочитанным нужно в любом случае, а сообщать ему не о чем.
        var to = Others([replaced], by);
        if (to.Count == 0) return;
        var next = await NameAsync(replacement, ct);
        await AddAsync(NotificationEvents.SignatoryReplaced, document, to, at,
            Text($"Согласующий заменён: {document.Title}", $"Место в листе согласования: {seat}", $"Новый согласующий: {next}"),
            new JsonObject { ["by"] = await NameAsync(by, ct), ["seats"] = new JsonArray(seat), ["signatory"] = next }, ct,
            linked: keepsAccess);
    }

    /// <summary>
    /// Согласующим, чья отметка ждала, когда круг прервался (этап 8, A1; UC-09): администратор принудительно сменил статус
    /// документа или другой согласующий вернул его с согласования. В тексте — кто и комментарий; когда — время самого
    /// уведомления. Документ ушёл из очереди, и ждавшее «ждёт вашего согласования» теряет смысл: непрочитанные такие по
    /// этому документу отмечаются прочитанными, иначе второй круг показал бы в колокольчике два одинаковых. Ссылку получают
    /// те, кому документ ещё открыт (<paramref name="linked"/>): остальным переход по ней дал бы 403 (правило A3).
    /// </summary>
    /// <param name="byTitle">Кем совершено действие: «Администратор» или «Согласующий».</param>
    public async Task ApprovalInterruptedAsync(
        Document document, Guid by, string byTitle, string comment, IReadOnlyList<Guid> linked, IReadOnlyList<Guid> unlinked,
        DateTimeOffset at, CancellationToken ct = default)
    {
        var all = linked.Concat(unlinked).ToList();
        if (all.Count == 0) return;
        foreach (var waiting in await db.Notifications.Where(n => all.Contains(n.RecipientId) && n.DocumentId == document.Id &&
                         n.EventType == NotificationEvents.AwaitingMark && n.ReadAt == null).ToListAsync(ct))
            waiting.ReadAt = at;

        var who = await NameAsync(by, ct);
        var phrase = Text($"Круг согласования прерван: {document.Title}", $"{byTitle}: {who}", $"Комментарий: {comment}");
        var parameters = new JsonObject { ["by"] = who, ["comment"] = comment, ["document_id"] = document.Id };
        if (linked.Count > 0) await AddAsync(NotificationEvents.ApprovalInterrupted, document, linked, at, phrase, parameters, ct);
        if (unlinked.Count > 0)
            await AddAsync(NotificationEvents.ApprovalInterrupted, document, unlinked, at, phrase, parameters, ct, linked: false);
    }

    /// <summary>
    /// Автору прежнего документа: согласован преемник, документ получил «устарел» (этап 8, A2). Событие — на каждый устаревший
    /// документ, поэтому автору РПД и автору её ФОС идёт по одному; совершившему согласование — нет. Ссылка ведёт на прежний
    /// документ (автору он открыт всегда), в тексте — преемник. <paramref name="byRpd"/> — это ФОС, устаревший вместе с РПД:
    /// преемником названа новая РПД. Название у прежнего документа и преемника обычно одно (дисциплина и набор), поэтому
    /// различает их дата согласования: прежнего — когда он был согласован, преемника — <paramref name="at"/>. Даты — по
    /// часовому поясу сервера (<paramref name="zone"/>).
    /// </summary>
    public async Task OutdatedAsync(
        Document outdated, Document successor, Guid by, TimeZoneInfo zone, DateTimeOffset at, CancellationToken ct = default,
        bool byRpd = false)
    {
        var to = Others([outdated.AuthorId], by);
        if (to.Count == 0) return;
        // Даты согласования у прежнего документа может не быть: возврат на исправление её сбрасывает (Document.ApprovedAt).
        var outdatedDate = outdated.ApprovedAt is { } approved ? $" (согласован {Day(approved, zone)})" : "";
        var successorDate = $" ({Day(at, zone)})";
        await AddAsync(NotificationEvents.DocumentOutdated, outdated, to, at,
            Text($"Документ устарел: {outdated.Title}{outdatedDate}",
                byRpd ? $"Согласована новая РПД: {successor.Title}{successorDate}. ФОС создан по прежней РПД" : $"Согласован новый документ: {successor.Title}{successorDate}"),
            new JsonObject { ["successor"] = successor.Title, ["successor_id"] = successor.Id.ToString() }, ct);
    }

    /// <summary>
    /// Тому, кто запустил формирование печатной формы: файл готов или не сформирован — тогда с причиной (этап 7, A3,
    /// FR-GEN-04, UC-10, шаг 4). Это итог его собственного запроса, поэтому фильтра «кроме совершившего» нет.
    /// Вызывается, когда задача уже завершена; уведомление ложится в то же сохранение, что и её завершение.
    /// </summary>
    public async Task PrintFinishedAsync(GenerationTask task, DateTimeOffset at, CancellationToken ct = default)
    {
        // Удалённый после постановки в очередь документ из выборки не исчезает: задача завершилась ошибкой, и причину
        // нужно показать, а не оборвать завершение исключением.
        var document = await db.Documents.IgnoreQueryFilters().AsNoTracking().SingleAsync(d => d.Id == task.DocumentId, ct);
        var format = task.Format.ToUpperInvariant();
        if (task.Status == GenerationStatuses.Succeeded)
        {
            await AddAsync(NotificationEvents.PrintReady, document, [task.RequestedBy], at,
                Text($"Печатная форма готова: {document.Title}", $"Формат: {format}"),
                new JsonObject { ["format"] = task.Format, ["task_id"] = task.Id }, ct);
            return;
        }

        // Сообщение исключения бывает многострочным: в ленте оно идёт одной фразой.
        var reason = string.Join(' ', (task.ErrorMessage ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (reason.Length == 0) reason = "причина не названа";
        await AddAsync(NotificationEvents.PrintFailed, document, [task.RequestedBy], at,
            Text($"Печатная форма не сформирована: {document.Title}", $"Формат: {format}", $"Причина: {reason}"),
            new JsonObject { ["format"] = task.Format, ["task_id"] = task.Id, ["reason"] = reason }, ct);
    }

    /// <summary>
    /// Автору: срок доработки истекает (этап 7, A6; FR-REV-08, «приближение дедлайна»). Создаёт ежедневная задача
    /// напоминаний за <c>Reminders:WarnDaysBefore</c> дней до срока: <paramref name="since"/> — когда документ вернулся на
    /// доработку, <paramref name="deadline"/> — срок. Даты в тексте — по часовому поясу сервера (<paramref name="zone"/>).
    /// <c>document_id</c> в параметрах — по нему задача узнаёт, что напоминание по этому пребыванию на доработке уже есть.
    /// </summary>
    public async Task ReworkDeadlineNearAsync(
        Document document, DateTimeOffset since, DateTimeOffset deadline, TimeZoneInfo zone, DateTimeOffset at,
        CancellationToken ct = default) =>
        await AddAsync(NotificationEvents.ReworkDeadlineNear, document, [document.AuthorId], at,
            Text($"Срок доработки истекает: {document.Title}", $"На доработке с {Day(since, zone)}",
                $"Срок доработки — до {Day(deadline, zone)}"),
            new JsonObject { ["document_id"] = document.Id, ["since"] = since, ["deadline"] = deadline }, ct);

    /// <summary>
    /// Заведующему кафедрой дисциплины и методистам: документ на доработке больше <paramref name="days"/> дней (этап 7,
    /// A6, FR-REV-09). Текст у всех один; <paramref name="linked"/> получают его со ссылкой на документ, а
    /// <paramref name="unlinked"/> — без неё: документ им недоступен, и переход по ссылке дал бы 403 (правило A3).
    /// Событие создаёт система, а не человек, поэтому фильтра «кроме совершившего» нет. Нет получателей — ничего не создаётся.
    /// </summary>
    public async Task ReworkOverdueAsync(
        Document document, int days, DateTimeOffset since, IReadOnlyList<Guid> linked, IReadOnlyList<Guid> unlinked,
        TimeZoneInfo zone, DateTimeOffset at, CancellationToken ct = default)
    {
        if (linked.Count + unlinked.Count == 0) return;
        var author = await NameAsync(document.AuthorId, ct);
        var phrase = Text($"На доработке больше {days} {DaysUnit(days)}: {document.Title}", $"Автор: {author}",
            $"На доработке с {Day(since, zone)}");
        var parameters = new JsonObject
        {
            ["document_id"] = document.Id, ["since"] = since, ["days"] = days, ["author"] = author
        };
        if (linked.Count > 0) await AddAsync(NotificationEvents.ReworkOverdue, document, linked, at, phrase, parameters, ct);
        if (unlinked.Count > 0) await AddAsync(NotificationEvents.ReworkOverdue, document, unlinked, at, phrase, parameters, ct, linked: false);
    }

    /// <summary>
    /// Слово «день» после «больше N»: родительный падеж — «больше 21 дня», но «больше 14 дней», «больше 22 дней»,
    /// «больше 11 дней».
    /// </summary>
    public static string DaysUnit(int days) => days % 10 == 1 && days % 100 != 11 ? "дня" : "дней";

    // Дата по часовому поясу сервера — так же, как в тексте дайджеста.
    private static string Day(DateTimeOffset moment, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(moment, zone).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);

    // linked: false — уведомление без ссылки на документ (document_id пуст), когда документ получателю недоступен;
    // название документа остаётся в тексте и параметрах.
    private async Task AddAsync(
        string eventType, Document document, IReadOnlyList<Guid> recipients, DateTimeOffset at, Phrase phrase, JsonObject parameters,
        CancellationToken ct, bool linked = true)
    {
        var discipline = await db.Disciplines.AsNoTracking().Where(d => d.Id == document.DisciplineId)
            .Select(d => new { d.Code, d.Name }).SingleAsync(ct);
        var payload = new JsonObject
        {
            ["text"] = phrase.Text, ["subject"] = phrase.Headline, ["title"] = document.Title,
            ["discipline_code"] = discipline.Code, ["discipline"] = discipline.Name
        };
        // Параметр без значения (нет комментария) в payload не пишется.
        foreach (var (key, value) in parameters)
            if (value is not null) payload[key] = value.DeepClone();
        Insert(eventType, linked ? document.Id : null, recipients, at, payload);
    }

    // Уведомление не о документе (закрепление дисциплин, этап 7, A10): без документа в payload и без ссылки.
    private void AddWithoutDocument(
        string eventType, IReadOnlyList<Guid> recipients, DateTimeOffset at, Phrase phrase, JsonObject parameters)
    {
        var payload = new JsonObject { ["text"] = phrase.Text, ["subject"] = phrase.Headline };
        foreach (var (key, value) in parameters)
            if (value is not null) payload[key] = value.DeepClone();
        Insert(eventType, null, recipients, at, payload);
    }

    private void Insert(string eventType, Guid? documentId, IReadOnlyList<Guid> recipients, DateTimeOffset at, JsonObject payload)
    {
        var json = payload.ToJsonString(Json);
        foreach (var recipient in recipients)
            db.Notifications.Add(new Notification
            {
                RecipientId = recipient, EventType = eventType, DocumentId = documentId, Payload = json, CreatedAt = at
            });
    }

    // Совершившему действие уведомление не нужно; одному получателю — не больше одного уведомления о событии.
    private static List<Guid> Others(IEnumerable<Guid> recipients, Guid by) => recipients.Where(id => id != by).Distinct().ToList();

    private async Task<string> NameAsync(Guid employeeId, CancellationToken ct) =>
        await db.Employees.AsNoTracking().Where(e => e.Id == employeeId).Select(e => e.ShortName).SingleOrDefaultAsync(ct) ?? "";

    // Фраза уведомления: заголовок — первое предложение, оно же тема письма (все фразы начинаются с него и называют
    // документ); Text — всё вместе.
    private readonly record struct Phrase(string Headline, string Text);

    // Предложения через пробел; точка в конце ставится, если её нет: «Фамилия И. О.» уже кончается точкой.
    private static Phrase Text(string headline, params string?[] details) => new(
        headline.Trim(),
        string.Join(' ', details.Prepend(headline).Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim())
            .Select(s => s[^1] is '.' or '!' or '?' ? s : s + ".")));
}
