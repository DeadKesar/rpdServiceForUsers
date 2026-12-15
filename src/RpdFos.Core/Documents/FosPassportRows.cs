using System.Text.Json.Nodes;

namespace RpdFos.Core.Documents;

internal static class FosPassportRows
{
    public const string SchemaId = "https://stankin.ru/schemas/fos/v2.json";
    private static IEnumerable<JsonObject> Rows(JsonNode? node) => (node as JsonArray ?? []).OfType<JsonObject>();
    private static int Number(JsonNode? node) => node is JsonValue v && v.TryGetValue<int>(out var n) ? n : 0;

    // Без прежнего снимка только дополняем паспорт: ручные строки старых ФОС остаются у автора.
    public static void Prepare(JsonObject payload, JsonNode? previous = null)
    {
        if (payload["linked_rpd"] is not JsonObject link ||
            (payload["passport"] ??= new JsonObject()) is not JsonObject passport ||
            (passport["sections"] ??= new JsonArray()) is not JsonArray rows ||
            (passport["indicators"] ??= new JsonArray()) is not JsonArray indicators) return;

        var sections = Rows(link["sections"]).Where(s => Number(s["number"]) > 0).ToList();
        if (previous is JsonObject old)
        {
            // У разделов нет постоянного идентификатора. Даже знакомый номер может относиться к другой теме.
            var before = Rows(old["sections"]).ToLookup(s => Number(s["number"]));
            var after = sections.ToLookup(s => Number(s["number"]));
            foreach (var row in rows.OfType<JsonObject>().ToList())
            {
                var n = Number(row["section_number"]);
                var title = before[n].FirstOrDefault()?["title"]?.ToString();
                if (before[n].Count() == 1 && after[n].Count() == 1 && !string.IsNullOrWhiteSpace(title)
                    && after[n].First()["title"]?.ToString() == title)
                {
                    row["competence_codes"] = after[n].First()["competence_codes"]?.DeepClone() ?? new JsonArray();
                    row["section_title"] ??= title;
                    continue;
                }
                if ((passport["pending_sections"] ??= new JsonArray()) is not JsonArray pending) continue;
                rows.Remove(row);
                if (row["tasks"] is JsonArray { Count: 0 } && title == row["section_title"]?.ToString()) continue;
                if (title != null) row["section_title"] ??= title;
                pending.Add(row);
            }
            if (passport["pending_sections"] is JsonArray { Count: 0 }) passport.Remove("pending_sections");
        }
        var numbers = rows.OfType<JsonObject>().Select(r => Number(r["section_number"])).ToHashSet();
        foreach (var section in sections)
        {
            var n = Number(section["number"]);
            if (!numbers.Add(n)) continue;
            var row = new JsonObject
            {
                ["section_number"] = n,
                ["competence_codes"] = section["competence_codes"]?.DeepClone() ?? new JsonArray(),
                ["tasks"] = new JsonArray()
            };
            if (section["title"] is { } name) row["section_title"] = name.DeepClone();
            rows.Add(row);
        }

        var codes = indicators.OfType<JsonObject>().Select(r => r["indicator_code"]?.ToString()).ToHashSet();
        foreach (var competence in Rows(link["competences"]))
        foreach (var indicator in Rows(competence["indicators"]))
        {
            if (indicator["code"]?.ToString() is not { Length: > 0 } code || !codes.Add(code)) continue;
            var matches = sections.Where(s => s["indicator_codes"] is JsonArray a && a.Any(i => i?.ToString() == code));
            indicators.Add(new JsonObject
            {
                ["competence_code"] = competence["code"]?.DeepClone(), ["indicator_code"] = code,
                ["rpd_section_numbers"] = new JsonArray(matches.Select(s => s["number"]!.DeepClone()).ToArray()),
                ["tasks"] = new JsonArray()
            });
        }
    }

    public static void Resolve(JsonObject passport, JsonObject pendingRow, int? target)
    {
        if (passport["pending_sections"] is not JsonArray pending || !pending.Contains(pendingRow)) return;
        if (target is int number)
        {
            var choices = Rows(passport["sections"]).Where(r => Number(r["section_number"]) == number).ToList();
            if (choices.Count != 1 || (choices[0]["tasks"] ??= new JsonArray()) is not JsonArray tasks) return;
            foreach (var reference in Rows(pendingRow["tasks"]))
                if (!tasks.Any(t => JsonNode.DeepEquals(t, reference))) tasks.Add(reference.DeepClone());
        }
        pending.Remove(pendingRow);
        if (pending.Count == 0) passport.Remove("pending_sections");
    }
}
