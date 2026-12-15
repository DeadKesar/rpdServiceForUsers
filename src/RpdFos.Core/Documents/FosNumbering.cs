using System.Text.Json;
using System.Text.Json.Nodes;

namespace RpdFos.Core.Documents;

/// <summary>Порядок частей и сквозная внутри раздела нумерация тестов одного снимка ФОС.</summary>
internal sealed class FosNumbering
{
    /// <summary>Группа банка: название, подзаголовок в печати, вид, форма контроля, семестры, задания.</summary>
    public sealed record BankGroup(
        string Name, string Subtitle, string Kind, string Control, IReadOnlyList<int> Semesters,
        IReadOnlyList<JsonElement> Tasks);

    /// <summary>Часть банка — приложение шаблона: заголовок и группы, печатаемые подзаголовками.</summary>
    public sealed record BankPart(string Title, IReadOnlyList<BankGroup> Groups);

    private static readonly Dictionary<string, string> Dative = new()
    {
        ["exam"] = "экзамену", ["credit"] = "зачёту", ["graded_credit"] = "дифференцированному зачёту"
    };

    private static readonly Dictionary<string, string> Genitive = new()
    {
        ["exam"] = "экзамена", ["credit"] = "зачёта", ["graded_credit"] = "дифференцированного зачёта"
    };

    public JsonObject Document { get; }
    public IReadOnlyList<BankGroup> Groups { get; }
    public IReadOnlyList<BankPart> Parts { get; }
    public IReadOnlyDictionary<(int Section, string Group, int Number), int> Numbers { get; }
    public ILookup<FosDistribution.TaskKey, (int Section, int Index)> ByTask =>
        field ??= Numbers.ToLookup(e => new FosDistribution.TaskKey(e.Key.Group, e.Key.Number),
            e => (e.Key.Section, e.Value));

    public FosNumbering(JsonElement payload)
        : this(payload, payload.ValueKind == JsonValueKind.Object ? JsonObject.Create(payload)! : new JsonObject()) { }

    public FosNumbering(JsonObject document)
        : this(JsonSerializer.SerializeToElement(new
        {
            task_bank = document["task_bank"],
            linked_rpd = new { semesters = (document["linked_rpd"] as JsonObject)?["semesters"] }
        }), document) { }

    private FosNumbering(JsonElement payload, JsonObject document)
    {
        Document = document;
        Groups = ReadGroups(payload);
        Parts = BuildParts(payload);
        Numbers = AssignNumbers();
    }

    private Dictionary<(int Section, string Group, int Number), int> AssignNumbers()
    {
        var result = new Dictionary<(int, string, int), int>();
        var sections = ((Document["passport"] as JsonObject)?["sections"] as JsonArray ?? [])
            .OfType<JsonObject>()
            .GroupBy(row => int.TryParse(row["section_number"]?.ToString(), out var n) ? n : 0)
            .Where(group => group.Key > 0);
        var tests = Parts.SelectMany(p => p.Groups).Where(g => g.Kind == "tests").ToList();
        foreach (var section in sections)
        {
            var assigned = section.SelectMany(row =>
                FosDistribution.Expand(Document, row["tasks"] as JsonArray ?? []).Tasks)
                .ToLookup(key => key.Group, key => key.Number);
            var next = 1;
            foreach (var group in tests)
                foreach (var number in assigned[group.Name].Distinct().Order())
                    result.Add((section.Key, group.Name, number), next++);
        }
        return result;
    }

    private static IReadOnlyList<BankGroup> ReadGroups(JsonElement payload) =>
        Items(Prop(payload, "task_bank")).Select(g =>
        {
            var name = Text(g, "group") ?? "";
            return new BankGroup(name, Text(g, "title") is { Length: > 0 } title ? title : name, Text(g, "kind") ?? "",
                Text(g, "control_form") ?? "",
                Items(Prop(g, "semesters")).Select(s => s.ValueKind == JsonValueKind.Number && s.TryGetInt32(out var n) ? n : 0)
                    .Where(n => n > 0).ToList(), Items(Prop(g, "tasks")));
        }).ToList();

    /// <summary>
    /// Части банка по порядку появления. Часть — вид заданий и вид аттестации (или текущий контроль); вид аттестации — из РПД
    /// по семестрам группы (снимок в <c>linked_rpd</c>), у группы нескольких семестров — по последнему: итог дисциплины
    /// подводится в нём. Группа без вида аттестации (нет семестров, нет их в РПД) — своя часть с названием группы.
    /// </summary>
    private IReadOnlyList<BankPart> BuildParts(JsonElement payload)
    {
        var parts = new List<(string Key, string Title, List<BankGroup> Groups)>();
        foreach (var group in Groups.Where(g => g.Tasks.Count > 0))
        {
            var attestation = group.Control == "current" ? null : Attestation(payload, group.Semesters);
            var (key, title) = group.Control == "current" ? ($"{group.Kind}|current", Title(group, "текущего контроля"))
                : attestation is not null ? ($"{group.Kind}|{attestation}", Title(group, null, attestation))
                : ($"{group.Kind}|group|{group.Name}", group.Subtitle);
            var found = parts.FindIndex(p => p.Key == key);
            if (found < 0) parts.Add((key, title, [group]));
            else parts[found].Groups.Add(group);
        }
        return parts.Select(p => new BankPart(p.Title, p.Groups)).ToList();
    }

    // «Вопросы для подготовки к экзамену»; «Комплект практических (тестовых) заданий, используемых при проведении экзамена».
    private static string Title(BankGroup group, string? current, string? attestation = null) =>
        group.Kind == "questions"
            ? current is not null ? "Вопросы для текущего контроля" : $"Вопросы для подготовки к {Dative[attestation!]}"
            : $"Комплект {(group.Kind == "tests" ? "тестовых" : "практических")} заданий, используемых при проведении " +
              (current ?? Genitive[attestation!]);

    private static string? Attestation(JsonElement payload, IReadOnlyList<int> semesters)
    {
        var rpd = Items(Prop(Prop(payload, "linked_rpd"), "semesters"));
        foreach (var semester in semesters.OrderByDescending(s => s))
        {
            var types = rpd.Where(s => Int(s, "number") == semester).SelectMany(s => Strings(Prop(s, "control_types"))).ToList();
            foreach (var type in new[] { "exam", "graded_credit", "credit" })
                if (types.Contains(type)) return type;
        }
        return null;
    }

    private static List<JsonElement> Items(JsonElement? array) =>
        array is { ValueKind: JsonValueKind.Array } a ? a.EnumerateArray().ToList() : [];

    private static List<string> Strings(JsonElement? array) =>
        Items(array).Where(i => i.ValueKind == JsonValueKind.String).Select(i => i.GetString()!.Trim()).Where(s => s.Length > 0).ToList();

    private static JsonElement? Prop(JsonElement? node, string name) =>
        node is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var v) ? v : null;

    private static string? Text(JsonElement? node, string name) =>
        name.Length > 0 && Prop(node, name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    private static int? Int(JsonElement? node, string name) =>
        Prop(node, name) is { ValueKind: JsonValueKind.Number } v && v.TryGetInt32(out var n) ? n : null;
}
