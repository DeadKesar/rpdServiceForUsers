using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using RpdFos.Core.Data;
using RpdFos.Core.Data.Entities;
using RpdFos.Core.DocumentTypes;

namespace RpdFos.Core.Documents;

/// <summary>Подтверждённый перенос в копии на новой схеме. Исходный документ не нужен.</summary>
public sealed class FosPassportMigration(AppDbContext db, DocumentHistory history, DocumentTypeRegistry registry)
{
    public async Task<bool> ApplyAsync(Document document, Guid by, CancellationToken ct)
    {
        if (document.Type != TemplateTypes.Fos) return false;
        var schema = await db.DocumentTemplates.IgnoreQueryFilters().Where(t => t.Id == document.TemplateId)
            .Select(t => t.Schema).SingleAsync(ct);
        if (JsonNode.Parse(schema)?["$id"]?.GetValue<string>() != registry.Get(DocumentTypeRegistry.Fos).SchemaId)
            return false;

        var payload = JsonNode.Parse(document.Payload)!.AsObject();
        if (!FosDistribution.Migrate(payload)) return false;

        if (document.Edit(payload.ToJsonString()) is { } previous) history.StatusChanged(document, previous, by);
        // Автосохранение могло бы заменить последний снимок до переноса.
        await history.SnapshotAsync(document, by, VersionTriggers.ManualSave, ct);
        return true;
    }
}
