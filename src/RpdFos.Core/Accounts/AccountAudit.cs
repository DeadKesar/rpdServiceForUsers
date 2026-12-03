using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using RpdFos.Core.Data;
using RpdFos.Core.Data.Entities;
using RpdFos.Core.Directory;

namespace RpdFos.Core.Accounts;

/// <summary>Сохраняет событие в транзакции изменения учётной записи. Объект — учётная запись Identity.</summary>
public sealed class AccountAudit(AppDbContext db, TimeProvider clock)
{
    public Task WriteAsync(ClaimsPrincipal actor, Guid accountId, string eventType, object? details, CancellationToken ct) =>
        WriteAsync(actor.FindFirst(DirectoryAccounts.SubjectClaim)!.Value, accountId, eventType, details, ct);

    public async Task WriteAsync(string subject, Guid accountId, string eventType, object? details, CancellationToken ct)
    {
        var employeeId = await db.Employees.Where(e => e.IdentitySubject == subject).Select(e => (Guid?)e.Id).SingleOrDefaultAsync(ct);
        var payload = JsonSerializer.SerializeToNode(details)?.AsObject() ?? new JsonObject();
        // У старой учётной записи может не быть строки справочника; автор всё равно известен по Identity.
        if (employeeId is null) payload["actor_subject"] = subject;
        db.AuditLog.Add(new AuditLogEntry
        {
            EntityType = AuditEntities.User, EntityId = accountId, EventType = eventType, UserId = employeeId,
            OccurredAt = clock.GetUtcNow(), Payload = payload.ToJsonString()
        });
        await db.SaveChangesAsync(ct);
    }
}
