using System.Text.Json.Nodes;

namespace RpdFos.Core.Documents;

/// <summary>Общие правила банка и паспорта для API и редактора.</summary>
internal static class FosDistribution
{
    internal readonly record struct TaskKey(string Group, int Number);
    internal sealed record Selection(HashSet<TaskKey> Tasks, List<JsonObject> Invalid);

    // Единственная граница обозначает один номер. Только отсутствие обеих означает «все».
    public static bool Contains(int? from, int? to, int number) =>
        number > 0 && number >= (from ?? to ?? 1) && number <= (to ?? from ?? int.MaxValue);

    public static HashSet<int> Select(int? from, int? to, IEnumerable<int> numbers) =>
        numbers.Where(n => Contains(from, to, n)).ToHashSet();

    public static bool IsComplete(int? from, int? to, IEnumerable<int> numbers)
    {
        var count = Select(from, to, numbers).Count;
        if (from is null && to is null) return count > 0;
        // Не перебираем потенциально огромный диапазон из документа.
        return count > 0 && count == (long)(to ?? from)!.Value - (from ?? to)!.Value + 1;
    }

    private static IEnumerable<JsonObject> Rows(JsonNode? node) => (node as JsonArray ?? []).OfType<JsonObject>();
    private static string Group(JsonObject row) =>
        row["group"] is JsonValue v && v.TryGetValue<string>(out var name) ? name : "";
    private static int? Number(JsonNode? value) =>
        value is JsonValue v && int.TryParse(v.ToString(), out var n) ? n : null;

    private static IEnumerable<int> Numbers(JsonObject block) =>
        Rows(block["tasks"]).Select(t => Number(t["number"]) ?? 0).Where(n => n > 0);

    public static Selection Expand(JsonObject payload, JsonArray references)
    {
        var bank = Rows(payload["task_bank"]).ToLookup(Group);
        var result = new Selection([], []);
        foreach (var link in Rows(references))
        {
            var name = Group(link);
            var from = Number(link["from"]);
            var to = Number(link["to"]);
            if (string.IsNullOrWhiteSpace(name) || bank[name].Count() != 1 ||
                link["from"] is not null && from is null || link["to"] is not null && to is null)
            {
                result.Invalid.Add(link);
                continue;
            }
            var selected = Select(from, to, Numbers(bank[name].Single()));
            if (!IsComplete(from, to, selected)) result.Invalid.Add(link);
            foreach (var n in selected) result.Tasks.Add(new(name, n));
        }
        return result;
    }

    public static HashSet<int> SectionsFor(JsonObject payload, TaskKey task) =>
        Rows((payload["passport"] as JsonObject)?["sections"])
            .Where(row => row["tasks"] is JsonArray refs && Expand(payload, refs).Tasks.Contains(task))
            .Select(row => Number(row["section_number"]) ?? 0).Where(n => n > 0).ToHashSet();

    public static IEnumerable<JsonObject> Collapse(string group, IEnumerable<int> numbers)
    {
        JsonObject? range = null;
        var last = 0;
        foreach (var n in numbers.Where(n => n > 0).Distinct().Order())
        {
            if (range is null || n != last + 1)
            {
                if (range is not null) yield return range;
                range = new() { ["group"] = group, ["from"] = n };
            }
            range["to"] = last = n;
        }
        if (range is not null) yield return range;
    }

    private static IEnumerable<JsonObject> SectionRows(JsonObject payload, bool includePending)
    {
        var passport = payload["passport"] as JsonObject;
        var rows = Rows(passport?["sections"]);
        return includePending ? rows.Concat(Rows(passport?["pending_sections"])) : rows;
    }

    public static HashSet<TaskKey> Assigned(JsonObject payload, bool includePending = false) =>
        SectionRows(payload, includePending).SelectMany(row => Expand(payload, row["tasks"] as JsonArray ?? []).Tasks).ToHashSet();

    public static (int Questions, int Practical, int Tests) Counts(JsonObject payload, JsonObject row)
    {
        var selected = Expand(payload, row["tasks"] as JsonArray ?? []).Tasks.ToLookup(t => t.Group);
        var bank = Rows(payload["task_bank"]).ToLookup(b => b["kind"]?.ToString());
        int Count(string kind) => bank[kind].Sum(block => selected[Group(block)].Count());
        return (Count("questions"), Count("tasks"), Count("tests"));
    }

    // Только для самопроверки преподавателя. В результаты валидации и расхождения с РПД не входит.
    public static IEnumerable<string> TestRecommendations(JsonObject payload)
    {
        const int recommended = 10;
        var snapshot = Rows((payload["linked_rpd"] as JsonObject)?["sections"]).ToLookup(s => Number(s["number"]));
        var tests = Rows(payload["task_bank"]).Where(g => g["kind"]?.ToString() == "tests").Select(Group).ToHashSet();
        foreach (var section in SectionRows(payload, false).GroupBy(row => Number(row["section_number"])))
        {
            if (section.Key is not > 0) continue;
            var forms = snapshot[section.Key].SelectMany(s => s["current_control_forms"] as JsonArray ?? [])
                .Select(f => f?.ToString()).Where(f => !string.IsNullOrWhiteSpace(f)).ToList();
            if (forms.Count > 0 && !forms.Any(f => System.Text.RegularExpressions.Regex.IsMatch(f!,
                    @"\bтест(ы|а|ов|ирование|ирования|ов[а-яё]+)?\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase))) continue;

            var count = section.SelectMany(row => Expand(payload, row["tasks"] as JsonArray ?? []).Tasks)
                .Distinct().Count(key => tests.Contains(key.Group));
            if (count >= recommended) continue;
            var noun = count switch { 1 => "тест", 2 or 3 or 4 => "теста", _ => "тестов" };
            var condition = forms.Count == 0 ? ", если предусмотрено тестирование" : "";
            yield return $"Раздел {section.Key}. Назначено {count} {noun}. Рекомендуется не менее {recommended}{condition}.";
        }
    }

    internal sealed record Suggestion(TaskKey Task, int[] Options, int? Definite);

    public static List<Suggestion> Suggestions(JsonObject payload)
    {
        var result = new List<Suggestion>();
        var assigned = Assigned(payload, includePending: true);
        var sections = Rows((payload["linked_rpd"] as JsonObject)?["sections"])
            .Where(s => Number(s["number"]) > 0)
            .SelectMany(s => Codes(s).Select(code => (code, number: Number(s["number"])!.Value)))
            .ToLookup(pair => pair.code, pair => pair.number);
        foreach (var group in Rows(payload["task_bank"]).GroupBy(Group))
        {
            if (string.IsNullOrWhiteSpace(group.Key) || group.Count() != 1) continue;
            foreach (var task in Rows(group.Single()["tasks"]))
            {
                var key = new TaskKey(group.Key, Number(task["number"]) ?? 0);
                if (key.Number <= 0 || assigned.Contains(key)) continue;
                var codes = Codes(task).ToArray();
                var options = codes.SelectMany(code => sections[code]).Distinct().Order().ToArray();
                if (options.Length == 0) continue;
                // Неизвестный индикатор тоже требует решения преподавателя.
                result.Add(new(key, options, options.Length == 1 && codes.All(sections.Contains) ? options[0] : null));
            }
        }
        return result;

        static IEnumerable<string> Codes(JsonObject row) =>
            (row["indicator_codes"] as JsonArray ?? []).Select(c => c?.ToString() ?? "").Where(c => c.Length > 0);
    }

    // Предпросмотр и применение используют один результат. null означает также будущие задания.
    public static JsonArray Change(JsonObject payload, JsonObject row, string group, IEnumerable<int>? numbers, bool add)
    {
        var links = row["tasks"]?.DeepClone() as JsonArray ?? [];
        var blocks = Rows(payload["task_bank"]).Where(b => Group(b) == group).ToArray();
        if (blocks.Length != 1 || string.IsNullOrWhiteSpace(group)) return links;
        var available = Numbers(blocks[0]).ToHashSet();
        var selected = numbers is null ? available : available.Intersect(numbers).ToHashSet();
        if (selected.Count == 0) return links;
        if (!add)
        {
            if (numbers is null) RemoveFrom(links, group, null, []);
            else foreach (var n in selected) RemoveFrom(links, group, n, available.Where(i => i != n));
            return links;
        }
        if (numbers is null)
        {
            RemoveFrom(links, group, null, []);
            links.Add(new JsonObject { ["group"] = group });
        }
        else
        {
            selected.ExceptWith(Expand(payload, links).Tasks.Where(t => t.Group == group).Select(t => t.Number));
            foreach (var range in Collapse(group, selected)) links.Add(range);
        }
        return links;
    }

    private static IEnumerable<(string Label, JsonArray Links)> Lists(JsonObject payload)
    {
        if (payload["passport"] is not JsonObject passport) yield break;
        foreach (var row in Rows(passport["sections"]))
            if (row["tasks"] is JsonArray links) yield return ($"раздел {row["section_number"]}", links);
        foreach (var row in Rows(passport["pending_sections"]))
            if (row["tasks"] is JsonArray links) yield return ($"прежний раздел {row["section_number"]}", links);
        foreach (var row in Rows(passport["indicators"]))
            if (row["tasks"] is JsonArray links) yield return ($"индикатор {row["indicator_code"]}", links);
    }

    public static bool Rename(JsonObject payload, string group, string newName)
    {
        var bank = Rows(payload["task_bank"]).ToLookup(Group);
        if (string.IsNullOrWhiteSpace(newName) || bank[group].Count() != 1 ||
            group != newName && bank.Contains(newName)) return false;
        bank[group].Single()["group"] = newName;
        if (!string.IsNullOrWhiteSpace(group))
            foreach (var link in Lists(payload).SelectMany(list => Rows(list.Links))
                         .Concat(FosIndicators.Edits(payload).Where(e => e["stale"] is null)).Where(r => Group(r) == group))
                link["group"] = newName;
        return true;
    }

    private static bool Matches(JsonObject link, string group, int? number) =>
        Group(link) == group && (number is null || Contains(Number(link["from"]), Number(link["to"]), number.Value));

    public static string? RemovalWarning(JsonObject payload, string group, int? number = null)
    {
        var affected = Lists(payload).Where(list => Rows(list.Links).Any(r => Matches(r, group, number))).ToList();
        if (affected.Count == 0) return null;
        var freeze = number.HasValue && affected.Any(list => Rows(list.Links)
            .Any(r => Group(r) == group && r["from"] is null && r["to"] is null));
        return $"Будут удалены связи с паспортом ({string.Join(", ", affected.Select(a => a.Label))})." +
            (freeze ? " Выбор «все» станет фиксированным. Новые задания в него не попадут." : "");
    }

    // Убираем номер из каждой пересекающейся ссылки, включая «все», до удаления из банка.
    public static void RemoveLinks(JsonObject payload, string group, int? number = null)
    {
        foreach (var edit in FosIndicators.Edits(payload).Where(e => Group(e) == group &&
                     (number is null || Number(e["number"]) == number))) edit["stale"] = true;
        var remaining = Rows(payload["task_bank"]).Where(b => Group(b) == group)
            .SelectMany(Numbers).Where(n => n != number).ToArray();
        foreach (var (_, links) in Lists(payload))
            RemoveFrom(links, group, number, remaining);
    }

    private static void RemoveFrom(JsonArray links, string group, int? number, IEnumerable<int> remaining)
    {
        for (var i = links.Count - 1; i >= 0; i--)
        {
            if (links[i] is not JsonObject link || !Matches(link, group, number)) continue;
            links.RemoveAt(i);
            if (number is null) continue;
            var from = Number(link["from"]);
            var to = Number(link["to"]);
            if (from is null && to is null)
            {
                foreach (var range in Collapse(group, remaining).Reverse()) links.Insert(i, range);
                continue;
            }
            // Сохраняем и ошибочные ссылки на другие номера, чтобы их можно было исправить.
            if (to > number)
            {
                var after = link.DeepClone();
                after["from"] = number.Value + 1;
                links.Insert(i, after);
            }
            if (from < number)
            {
                link["to"] = number.Value - 1;
                links.Insert(i, link);
            }
        }
    }

    internal sealed record Transfer(string Group, int? OldSection, bool AssignAll, int[] Unassigned, string Reason);

    public static IReadOnlyList<Transfer> Preview(JsonObject payload)
    {
        var snapshot = Rows((payload["linked_rpd"] as JsonObject)?["sections"]).ToLookup(s => Number(s["number"]));
        var rows = SectionRows(payload, includePending: true).ToList();
        var links = rows.SelectMany(row => Rows(row["tasks"])).ToLookup(Group);
        var assigned = rows.Where(r => r["tasks"] is JsonArray)
            .SelectMany(r => Expand(payload, r["tasks"]!.AsArray()).Tasks).ToHashSet();
        var bank = Rows(payload["task_bank"]).ToLookup(Group);
        var preview = new List<Transfer>();
        foreach (var block in Rows(payload["task_bank"]).Where(b => b.ContainsKey("section_number")))
        {
            var name = Group(block);
            var old = Number(block["section_number"]);
            var reason = links.Contains(name) ? "Сохранятся назначения таблицы 1." :
                string.IsNullOrWhiteSpace(name) || bank[name].Count() != 1 ? "Проверьте название группы." :
                old is not > 0 || snapshot[old].Count() != 1 ? "В снимке РПД нет однозначного раздела. Распределите вручную." :
                rows.Count(r => Number(r["section_number"]) == old) > 1 ? "В паспорте несколько строк раздела. Проверьте их." : "";
            var rest = Numbers(block).Where(n => !assigned.Contains(new(name, n))).Distinct().Order().ToArray();
            preview.Add(new(name, old, reason == "", reason == "" ? [] : rest,
                reason == "" ? $"Все задания будут назначены разделу {old}." : reason));
        }
        return preview;
    }

    public static bool Migrate(JsonObject payload)
    {
        var preview = Preview(payload);
        if (preview.Count == 0) return false;
        foreach (var transfer in preview.Where(p => p.AssignAll))
        {
            var snapshot = Rows(payload["linked_rpd"]!["sections"]).Single(s => Number(s["number"]) == transfer.OldSection);
            var passport = (payload["passport"] ??= new JsonObject()).AsObject();
            var sections = (passport["sections"] ??= new JsonArray()).AsArray();
            var row = Rows(sections).SingleOrDefault(r => Number(r["section_number"]) == transfer.OldSection);
            if (row is null)
            {
                row = new()
                {
                    ["section_number"] = transfer.OldSection,
                    ["competence_codes"] = snapshot["competence_codes"]?.DeepClone() ?? new JsonArray()
                };
                if (snapshot["title"] is { } title) row["section_title"] = title.DeepClone();
                sections.Add(row);
            }
            (row["tasks"] ??= new JsonArray()).AsArray().Add(new JsonObject { ["group"] = transfer.Group });
        }
        foreach (var block in Rows(payload["task_bank"])) block.Remove("section_number");
        FosIndicators.Apply(payload);
        return true;
    }
}
