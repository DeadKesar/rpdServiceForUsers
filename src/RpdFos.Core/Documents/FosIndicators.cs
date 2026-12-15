using System.Text.Json.Nodes;
using static RpdFos.Core.Documents.FosDistribution;

namespace RpdFos.Core.Documents;

/// <summary>Расчёт не меняет снимок. В tasks сохраняется объединение, в результате остаётся раздел каждого задания.</summary>
internal static class FosIndicators
{
    internal record Section(int Number, string[] Codes, bool FromPlan, JsonObject? Row, string[] Obsolete);
    internal record Pair(int Section, TaskKey Task);
    internal record Choice(Pair Pair, string Code, bool Automatic, bool? Decision, bool Marked)
    {
        public bool Included => Decision ?? Automatic;
        public bool Pending => !Automatic && Decision is null;
        public string Reason => Decision switch
        {
            true => "подтверждено преподавателем",
            false => "исключено преподавателем",
            _ when Pending => "требует подтверждения",
            _ => Marked ? "отметка задания" : "единственный индикатор раздела"
        };
    }

    public sealed class Result
    {
        public Dictionary<string, string> Competences { get; } = [];
        internal List<Section> Sections { get; } = [];
        internal List<Choice> Choices { get; } = [];
        internal List<Pair> Conflicts { get; } = [];
        public HashSet<JsonObject> Stale { get; } = [];

        public int[] Numbers(string code) => Sections.Where(s => s.Codes.Contains(code)).Select(s => s.Number).Order().ToArray();
        public JsonArray References(string code)
        {
            var tasks = Choices.Where(c => c.Code == code && c.Included).Select(c => c.Pair.Task);
            return new(tasks.GroupBy(t => t.Group).OrderBy(g => g.Key, StringComparer.Ordinal)
                .SelectMany(g => Collapse(g.Key, g.Select(t => t.Number))).ToArray());
        }
    }

    public static IEnumerable<JsonObject> Rows(JsonNode? node) => (node as JsonArray ?? []).OfType<JsonObject>();
    private static int Number(JsonNode? node) => int.TryParse(node?.ToString(), out var n) ? n : 0;
    private static string[] Codes(JsonNode? node) => (node as JsonArray ?? []).Select(c => c?.ToString() ?? "")
        .Where(c => !string.IsNullOrWhiteSpace(c)).Distinct().ToArray();
    public static bool Auto(JsonObject row) => row["mode"]?.ToString() == "auto";
    private static Pair Key(JsonObject edit) => new(Number(edit["section"]), new(edit["group"]?.ToString() ?? "", Number(edit["number"])));
    public static IEnumerable<JsonObject> Edits(JsonObject payload) =>
        Rows((payload["passport"] as JsonObject)?["indicators"]).SelectMany(r => Rows(r["overrides"]));

    public static Result Calculate(JsonObject payload)
    {
        var result = new Result();
        if (payload["linked_rpd"] is not JsonObject link) return result;
        foreach (var comp in Rows(link["competences"]))
        foreach (var indicator in Rows(comp["indicators"]))
            if (indicator["code"]?.ToString() is { Length: > 0 } code)
                result.Competences.TryAdd(code, comp["code"]?.ToString() ?? "");

        var passport = payload["passport"] as JsonObject;
        var rows = Rows(passport?["sections"]).ToLookup(r => Number(r["section_number"]));
        var edits = Rows(passport?["indicators"]).SelectMany(r => Rows(r["overrides"])
            .Select(e => (Code: r["indicator_code"]?.ToString(), Edit: e))).ToList();
        result.Stale.UnionWith(edits.Select(e => e.Edit));
        var active = edits.Where(e => e.Edit["stale"] is null)
            .ToLookup(e => (e.Code, Key(e.Edit)), e => e.Edit);
        var bank = Rows(payload["task_bank"]).SelectMany(b => Rows(b["tasks"])
            .Select(t => (Key: new TaskKey(b["group"]?.ToString() ?? "", Number(t["number"])), Task: t)))
            .ToLookup(t => t.Key, t => t.Task);

        foreach (var topic in Rows(link["sections"]).GroupBy(s => Number(s["number"])))
        {
            var n = topic.Key;
            if (n <= 0 || topic.Count() != 1) continue;
            var row = rows[n].Count() == 1 ? rows[n].Single() : null;
            var planned = Codes(topic.Single()["indicator_codes"]).Where(result.Competences.ContainsKey).ToArray();
            var selected = Codes(row?["selected_indicators"]);
            var codes = planned.Length > 0 ? planned : selected.Where(result.Competences.ContainsKey).ToArray();
            var obsolete = Codes(row?["obsolete_indicators"]).Union(planned.Length > 0 ? selected : selected.Except(codes)).ToArray();
            result.Sections.Add(new(n, codes, planned.Length > 0, row, obsolete));
            if (codes.Length == 0 || row?["tasks"] is not JsonArray refs) continue;

            foreach (var task in Expand(payload, refs).Tasks.OrderBy(t => t.Group, StringComparer.Ordinal).ThenBy(t => t.Number))
            {
                if (bank[task].Count() != 1) continue;
                var pair = new Pair(n, task);
                var marks = Codes(bank[task].Single()["indicator_codes"]);
                var options = marks.Length == 0 ? codes : codes.Intersect(marks).ToArray();
                if (options.Length == 0) result.Conflicts.Add(pair);
                foreach (var code in options)
                {
                    var edit = active[(code, pair)].FirstOrDefault();
                    bool? decision = null;
                    if (edit?["include"] is JsonValue value && value.TryGetValue<bool>(out var include))
                    {
                        result.Stale.Remove(edit);
                        decision = include;
                    }
                    result.Choices.Add(new(pair, code, options.Length == 1 || marks.Length > 0, decision, marks.Length > 0));
                }
            }
        }
        return result;
    }

    // Показываем только те пары, для которых явные отметки банка допускают этот индикатор.
    internal static IEnumerable<Pair> Additions(JsonObject payload, Result result, string code)
    {
        var bank = Rows(payload["task_bank"]).GroupBy(b => b["group"]?.ToString())
            .Where(g => !string.IsNullOrWhiteSpace(g.Key) && g.Count() == 1)
            .SelectMany(g => Rows(g.Single()["tasks"]).GroupBy(t => Number(t["number"]))
                .Where(t => t.Key > 0 && t.Count() == 1)
                .Where(t => Codes(t.Single()["indicator_codes"]) is not { Length: > 0 } marks || marks.Contains(code))
                .Select(t => new TaskKey(g.Key!, t.Key))).ToList();
        foreach (var section in result.Sections.Where(s => s.Codes.Contains(code) && s.Row is not null))
        {
            var assigned = Expand(payload, section.Row!["tasks"] as JsonArray ?? []).Tasks;
            foreach (var key in bank.Where(k => !assigned.Contains(k))) yield return new(section.Number, key);
        }
    }

    internal static bool AddWithSection(JsonObject payload, JsonObject row, Pair pair)
    {
        var code = row["indicator_code"]?.ToString() ?? "";
        var result = Calculate(payload);
        if (!Auto(row) || !Additions(payload, result, code).Contains(pair)) return false;
        var section = result.Sections.Single(s => s.Number == pair.Section).Row!;
        section["tasks"] = Change(payload, section, pair.Task.Group, [pair.Task.Number], true);
        var choice = Calculate(payload).Choices.Single(c => c.Code == code && c.Pair == pair);
        if (!choice.Automatic) Decide(row, pair, true);
        Apply(payload);
        return true;
    }

    public static void Apply(JsonObject payload)
    {
        if (payload["passport"] is not JsonObject passport || payload["linked_rpd"] is not JsonObject) return;
        var result = Calculate(payload);
        foreach (var edit in result.Stale) edit["stale"] = true;
        foreach (var section in result.Sections.Where(s => s.Obsolete.Length > 0 && s.Row is not null))
        {
            var row = section.Row!;
            row["obsolete_indicators"] = new JsonArray(section.Obsolete.Select(c => (JsonNode)c).ToArray());
            if (section.FromPlan || section.Codes.Length == 0) row.Remove("selected_indicators");
            else row["selected_indicators"] = new JsonArray(section.Codes.Select(c => (JsonNode)c).ToArray());
        }
        foreach (var row in Rows(passport["indicators"]).Where(Auto))
        {
            var code = row["indicator_code"]?.ToString() ?? "";
            if (result.Competences.TryGetValue(code, out var competence)) row["competence_code"] = competence;
            row["rpd_section_numbers"] = new JsonArray(result.Numbers(code).Select(n => (JsonNode)n).ToArray());
            row["tasks"] = result.References(code);
        }
    }

    internal static void Decide(JsonObject row, Pair pair, bool? include)
    {
        var edits = (row["overrides"] ??= new JsonArray()).AsArray();
        foreach (var old in Rows(edits).Where(e => Key(e) == pair && e["stale"] is null).ToList()) edits.Remove(old);
        if (include.HasValue)
            edits.Add(new JsonObject { ["section"] = pair.Section, ["group"] = pair.Task.Group,
                ["number"] = pair.Task.Number, ["include"] = include.Value });
        if (edits.Count == 0) row.Remove("overrides");
    }

    public static void Reset(JsonObject row)
    {
        row.Remove("overrides");
        row["mode"] = "auto";
    }
}
