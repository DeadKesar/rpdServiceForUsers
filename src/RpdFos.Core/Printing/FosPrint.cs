using System.Text.Json;
using System.Text.Json.Nodes;
using RpdFos.Core.Documents;

namespace RpdFos.Core.Printing;

/// <summary>
/// Печатная форма ФОС (этап 7, B9): разделы содержимого — в значения закладок шаблона оформления v2. Здесь же части банка
/// заданий (заголовок части — по виду аттестации РПД из снимка), строки двух таблиц паспорта с числом заданий по банку
/// и билеты. Только чтение содержимого: ничего не вычисляется заново в документе и не меняется.
/// </summary>
internal static class FosPrint
{
    public sealed record SectionRow(int Number, string Title, string Competences, int Questions, int Tasks, int Tests);

    public sealed record PassportRow(string Competence, string Indicator, IReadOnlyList<string> Sections, IReadOnlyList<string> Tasks);

    // Заглушки необязательных разделов (FR-VAL: раздел может быть пуст, печатается формулировка, а не пустое место).
    private const string NoCurrentControl = "Мероприятия текущего контроля в фонде оценочных средств не предусмотрены.";
    private const string NoMeans = "Оценочные средства, кроме заданий банка, в фонде не предусмотрены.";

    /// <summary>Места содержимого, которые печатает этот класс, а не общий разбор по схеме.</summary>
    public static bool Handles(string pointer) =>
        pointer is "/current_control" or "/evaluation_means" or "/evaluation_scale" or "/task_bank" or "/approval_sheet/developers"
            or "/exam_tickets/0/questions";

    public static PrintValue Render(PrintContext c, string pointer) => pointer switch
    {
        "/current_control" => CurrentControl(c),
        "/evaluation_means" => Means(c),
        "/evaluation_scale" => Scale(c),
        "/task_bank" => c.PartIndex is { } index && c.Numbering.Parts.ElementAtOrDefault(index) is { } part
            ? PartContent(c, part) : PrintValue.Empty,
        "/approval_sheet/developers" => Developers(c),
        _ => TicketQuestions(c, pointer)
    };

    // ---------- Банк заданий ----------

    private static PrintValue PartContent(PrintContext c, FosNumbering.BankPart part)
    {
        var blocks = new List<PrintBlock>();
        if (part.Groups[0].Kind != "tests")
        {
            foreach (var group in part.Groups)
            {
                blocks.Add(PrintParagraph.Plain(group.Subtitle, bold: true));
                foreach (var task in group.Tasks)
                    AddTask(task, Int(task, "number")?.ToString());
            }
            return new PrintValue(blocks);
        }

        // Раздел группирует задания только внутри своей части, а нумерация общая для всех частей.
        var tests = from bank in part.Groups
                    from task in bank.Tasks.OrderBy(t => Int(t, "number"))
                    let number = Int(task, "number")
                    from entry in c.Numbering.ByTask[new(bank.Name, number ?? 0)].DefaultIfEmpty()
                    select new { Group = bank, Task = task, entry.Section,
                        Label = entry.Section > 0 ? $"{entry.Section}.{entry.Index}" : number?.ToString() };

        foreach (var section in tests.GroupBy(t => t.Section).OrderBy(s => s.Key == 0).ThenBy(s => s.Key))
        {
            blocks.Add(PrintParagraph.Plain(section.Key > 0 ? $"Раздел {section.Key}" : "Без раздела", bold: true));
            foreach (var group in section.GroupBy(t => t.Group))
            {
                var title = group.Key.Subtitle;
                if (section.Key == 0 && title != group.Key.Name) title += $" ({group.Key.Name})";
                blocks.Add(PrintParagraph.Plain(title, bold: true));
                foreach (var test in group) AddTask(test.Task, test.Label);
            }
        }
        return new PrintValue(blocks);

        void AddTask(JsonElement task, string? label) =>
            blocks.AddRange(Lead(new PrintRun(label + ". "), Rich(c, Text(task, "text"))));
    }

    // ---------- Билеты ----------

    // Вопросы билета нумерованными абзацами «1.», «2.»: вопрос — форматированный текст, он может содержать таблицу и рисунок.
    private static PrintValue TicketQuestions(PrintContext c, string pointer)
    {
        var questions = Items(c.At(pointer));
        var blocks = new List<PrintBlock>();
        for (var i = 0; i < questions.Count; i++)
            blocks.AddRange(Lead(new PrintRun($"{i + 1}. "), Rich(c, questions[i].ValueKind == JsonValueKind.String ? questions[i].GetString() : null)));
        return new PrintValue(blocks);
    }

    // ---------- Подпись составителей ----------

    // «Составитель доцент ______ И. О. Фамилия» по строке на составителя; нет составителей — бланк шаблона остаётся.
    private static PrintValue Developers(PrintContext c) =>
        new(Items(c.At("/approval_sheet/developers"))
            .Where(d => !string.IsNullOrWhiteSpace(Text(d, "position")) || !string.IsNullOrWhiteSpace(Text(d, "name_for_document")))
            .Select(d => (PrintBlock)PrintParagraph.Plain(
                $"Составитель {Text(d, "position")?.Trim()} ____________________ {PrintNames.NoBreak(Text(d, "name_for_document") ?? "")}"))
            .ToList());

    // ---------- Текущий контроль и оценочные средства ----------

    private static PrintValue CurrentControl(PrintContext c)
    {
        var blocks = new List<PrintBlock>();
        var forms = Strings(c.At("/current_control/forms"));
        if (forms.Count > 0)
            blocks.Add(new PrintParagraph([new PrintRun("Формы текущей аттестации: ", Bold: true), new PrintRun(string.Join("; ", forms) + ".")]));

        string? module = null;
        foreach (var activity in Items(c.At("/current_control/activities")))
        {
            if (Text(activity, "module") is { Length: > 0 } name && name != module)
                blocks.Add(PrintParagraph.Plain(module = name, bold: true));
            blocks.AddRange(Lead(new PrintRun((Text(activity, "title") ?? "").TrimEnd('.') + ". ", Bold: true), Rich(c, Text(activity, "description"))));
        }

        var variants = Items(c.At("/current_control/variants")).Select(v => Rich(c, v.ValueKind == JsonValueKind.String ? v.GetString() : null))
            .Where(b => b.Count > 0).ToList();
        if (variants.Count > 0)
        {
            blocks.Add(PrintParagraph.Plain("Программы и типовые варианты", bold: true));
            foreach (var variant in variants) blocks.AddRange(variant);
        }

        if (Rich(c, RawString(c.At("/current_control/rating"))) is { Count: > 0 } rating)
        {
            blocks.Add(PrintParagraph.Plain("Модульно-рейтинговые атрибуты", bold: true));
            blocks.AddRange(rating);
        }
        return blocks.Count == 0 ? PrintValue.Text(NoCurrentControl) : new PrintValue(blocks);
    }

    // «Методические материалы, определяющие процедуры оценивания»: наименование, описание, критерии и проверяемые индикаторы.
    private static PrintValue Means(PrintContext c)
    {
        var blocks = new List<PrintBlock>();
        var number = 0;
        foreach (var means in Items(c.At("/evaluation_means")))
        {
            blocks.Add(PrintParagraph.Plain($"{++number}. {Text(means, "title")}", bold: true));
            blocks.AddRange(Rich(c, Text(means, "description")));
            var criteria = Rich(c, Text(means, "criteria"));
            if (criteria.Count > 0)
            {
                blocks.Add(PrintParagraph.Plain("Критерии оценки", bold: true));
                blocks.AddRange(criteria);
            }
            if (Strings(Prop(means, "indicator_codes")) is { Count: > 0 } codes)
                blocks.Add(new PrintParagraph([new PrintRun("Проверяемые индикаторы: ", Bold: true), new PrintRun(string.Join(", ", codes) + ".")]));
        }
        return blocks.Count == 0 ? PrintValue.Text(NoMeans) : new PrintValue(blocks);
    }

    // ---------- Критерии формирования оценок ----------

    // Типовые критерии разд. 6 Положения о порядке формирования ФОС (2022): баллов в них нет.
    private static readonly (string Grade, string Description)[] FivePoint =
    [
        ("Отлично", "Обучающийся овладел элементами компетенции «знать», «уметь» и «владеть», проявил всесторонние и глубокие знания " +
            "программного материала по дисциплине, освоил основную и дополнительную литературу, обнаружил творческие способности в понимании, " +
            "изложении и практическом использовании усвоенных знаний."),
        ("Хорошо", "Обучающийся овладел элементами компетенции «знать» и «уметь», проявил полное знание программного материала по дисциплине, " +
            "освоил основную рекомендованную литературу, обнаружил стабильный характер знаний и умений и способен к их самостоятельному " +
            "применению и обновлению в ходе последующего обучения и практической деятельности."),
        ("Удовлетворительно", "Обучающийся овладел элементами компетенции «знать», проявил знания основного программного материала по " +
            "дисциплине в объёме, необходимом для последующего обучения и предстоящей практической деятельности, знаком с основной " +
            "рекомендованной литературой, но допустил неполные или слабо аргументированные ответы, испытывает затруднения в выполнении " +
            "практических заданий."),
        ("Неудовлетворительно", "Обучающийся не овладел ни одним из элементов компетенции, обнаружил значительные пробелы в знании " +
            "программного материала по дисциплине, допустил принципиальные ошибки при применении теоретических знаний, которые не " +
            "позволяют ему продолжить обучение или приступить к практической деятельности без дополнительной подготовки по данной дисциплине.")
    ];

    private static readonly (string Grade, string Description)[] PassFail =
    [
        ("Зачтено", "Соответствует критериям оценок «отлично», «хорошо» и «удовлетворительно»."),
        ("Не зачтено", "Соответствует критерию оценки «неудовлетворительно».")
    ];

    // Пустая шкала — типовые критерии по виду аттестации РПД: один зачёт — «зачтено / не зачтено», иначе пятибалльная.
    private static PrintValue Scale(PrintContext c)
    {
        var custom = Items(c.At("/evaluation_scale/criteria"))
            .Select(i => (Grade: Text(i, "grade") ?? "", Description: Text(i, "description") ?? "", Min: Num(i, "min_score"), Max: Num(i, "max_score")))
            .Where(i => i.Grade.Length > 0 || i.Description.Length > 0).ToList();
        if (custom.Count == 0)
        {
            var type = Text(c.At("/evaluation_scale"), "type");
            var types = Items(c.At("/linked_rpd/semesters")).SelectMany(s => Strings(Prop(s, "control_types"))).ToList();
            var passFail = type == "pass_fail" || (string.IsNullOrEmpty(type) && types.Count > 0 && types.All(t => t == "credit"));
            custom = (passFail ? PassFail : FivePoint).Select(t => (t.Grade, t.Description, (double?)null, (double?)null)).ToList();
        }

        var scored = custom.Any(i => i.Min is not null || i.Max is not null);
        var rows = new List<PrintTableRow> { Row(true, "Оценка", scored ? "Баллы" : null, "Критерии оценки") };
        rows.AddRange(custom.Select(i => Row(false, i.Grade, scored ? Scores(i.Min, i.Max) : null, i.Description)));
        return new PrintValue([new PrintTable(rows)]);

        static PrintTableRow Row(bool header, string grade, string? scores, string description) =>
            new(new[] { grade, scores, description }.Where(t => t is not null)
                .Select(t => new PrintTableCell([PrintParagraph.Plain(t!)], Header: header)).ToList());
    }

    private static string Scores(double? min, double? max) => (min, max) switch
    {
        (null, null) => "",
        (null, _) => $"до {max}",
        (_, null) => $"от {min}",
        _ => $"{min}–{max}"
    };

    // ---------- Паспорт ----------

    /// <summary>Таблица 1 паспорта: разделы, компетенции и число вопросов, заданий и тестов — по банку, а не по вводу.</summary>
    public static IReadOnlyList<SectionRow> SectionRows(PrintContext c)
    {
        var payload = c.Numbering.Document;
        var rpdSections = Items(c.At("/linked_rpd/sections"));
        return FosIndicators.Rows((payload["passport"] as JsonObject)?["sections"]).Select(row =>
        {
            var number = int.TryParse(row["section_number"]?.ToString(), out var n) ? n : 0;
            var title = row["section_title"]?.ToString() is { Length: > 0 } own ? own
                : Text(rpdSections.FirstOrDefault(s => Int(s, "number") == number), "title") ?? $"Раздел {number}";
            var counts = FosDistribution.Counts(payload, row);
            var codes = (row["competence_codes"] as JsonArray ?? []).Select(x => x?.ToString()?.Trim()).Where(x => !string.IsNullOrEmpty(x));
            return new SectionRow(number, title, string.Join(", ", codes), counts.Questions, counts.Practical, counts.Tests);
        }).ToList();
    }

    /// <summary>Таблица 2 паспорта: компетенция, индикатор, разделы РПД и ссылки на задания по порядку строк паспорта.</summary>
    public static IReadOnlyList<PassportRow> PassportRows(PrintContext c)
    {
        var payload = c.Numbering.Document;
        var calculated = FosIndicators.Calculate(payload);
        var competences = Items(c.At("/linked_rpd/competences"));
        var indicators = Items(c.At("/competence_indicators"));
        var rpdSections = Items(c.At("/linked_rpd/sections")).Where(s => Int(s, "number") > 0)
            .ToLookup(s => Int(s, "number")!.Value, s => Text(s, "title"));
        return FosIndicators.Rows((payload["passport"] as JsonObject)?["indicators"]).Select(row =>
        {
            var indicatorCode = row["indicator_code"]?.ToString() ?? "";
            var auto = FosIndicators.Auto(row);
            var competenceCode = (auto ? calculated.Competences.GetValueOrDefault(indicatorCode) : null)
                ?? row["competence_code"]?.ToString() ?? "";
            var formulation = Text(competences.FirstOrDefault(x => Text(x, "code") == competenceCode), "formulation");
            var text = Text(indicators.FirstOrDefault(x => Text(x, "code") == indicatorCode), "text")
                ?? Text(competences.SelectMany(x => Items(Prop(x, "indicators"))).FirstOrDefault(x => Text(x, "code") == indicatorCode), "text");
            var selected = auto ? calculated.Numbers(indicatorCode).ToHashSet()
                : (row["rpd_section_numbers"] as JsonArray ?? []).Select(x => int.TryParse(x?.ToString(), out var n) ? n : 0)
                    .Where(n => n > 0).ToHashSet();
            List<string> sections = selected.Count > 0 && selected.SetEquals(rpdSections.Select(g => g.Key))
                ? ["Все разделы"]
                : selected.Order().Select(n => rpdSections[n].FirstOrDefault() is { Length: > 0 } title ? $"{n}. {title}" : $"Раздел {n}").ToList();

            // Объединение tasks не хранит, в каком разделе преподаватель исключил повторно использованный тест.
            var pairs = auto ? calculated.Choices.Where(x => x.Code == indicatorCode && x.Included).Select(x => x.Pair).ToHashSet() : null;
            var tasks = pairs?.Select(p => p.Task).ToHashSet() ?? FosDistribution.Expand(payload, row["tasks"] as JsonArray ?? []).Tasks;
            var links = Describe(c.Numbering, tasks, selected, pairs).ToList();
            return new PassportRow($"{competenceCode}. {formulation}".TrimEnd('.', ' '), $"{indicatorCode}. {text}".TrimEnd('.', ' '), sections, links);
        }).ToList();
    }

    private static IEnumerable<string> Describe(FosNumbering map, HashSet<FosDistribution.TaskKey> tasks,
        HashSet<int> sections, HashSet<FosIndicators.Pair>? pairs)
    {
        var byGroup = tasks.ToLookup(t => t.Group);
        foreach (var bank in map.Groups)
        {
            var selected = byGroup[bank.Name];
            if (!selected.Any()) continue;
            if (bank.Kind != "tests")
            {
                yield return $"{bank.Name}: {Ranges(selected.Select(t => t.Number))}";
                continue;
            }

            var assigned = from key in selected
                           from entry in map.ByTask[key]
                           where pairs?.Contains(new(entry.Section, key)) ?? (sections.Count == 0 || sections.Contains(entry.Section))
                           select entry;
            var labels = TestLabels(assigned);
            if (labels.Length > 0) yield return $"{bank.Name}: {labels}";
            // Старая ручная ссылка может указывать на тест только вне выбранных разделов.
            if (pairs is null && sections.Count > 0)
            {
                var other = selected.Where(key => !map.ByTask[key].Any(p => sections.Contains(p.Section)))
                    .SelectMany(key => map.ByTask[key]);
                var outside = TestLabels(other);
                if (outside.Length > 0) yield return $"{bank.Name} (в других разделах): {outside}";
            }
            var unassigned = selected.Where(t => !map.ByTask.Contains(t)).Select(t => t.Number).ToList();
            if (unassigned.Count > 0) yield return $"{bank.Name} (Без раздела): {Ranges(unassigned)}";
        }
    }

    private static string TestLabels(IEnumerable<(int Section, int Index)> entries) =>
        string.Join(", ", entries.GroupBy(p => p.Section).OrderBy(s => s.Key)
            .Select(s => Ranges(s.Select(p => p.Index), $"{s.Key}.")));

    private static string Ranges(IEnumerable<int> numbers, string prefix = "") =>
        string.Join(", ", FosDistribution.Collapse("", numbers).Select(range =>
        {
            var first = range["from"]!.GetValue<int>();
            var last = range["to"]!.GetValue<int>();
            return first == last ? $"{prefix}{first}" : $"{prefix}{first}–{prefix}{last}";
        }));

    // ---------- Общее ----------

    // Абзац с выделенным началом: «1. Текст» — номер в первом абзаце; список или таблица в начале — номер отдельным абзацем.
    private static IEnumerable<PrintBlock> Lead(PrintRun lead, IReadOnlyList<PrintBlock> blocks)
    {
        if (blocks.Count > 0 && blocks[0] is PrintParagraph { List: PrintListKind.None } first)
            return blocks.Skip(1).Prepend(first with { Runs = first.Runs.Prepend(lead).ToList() });
        return blocks.Prepend(new PrintParagraph([lead with { Text = lead.Text.TrimEnd() }]));
    }

    private static IReadOnlyList<PrintBlock> Rich(PrintContext c, string? html) =>
        string.IsNullOrWhiteSpace(html) ? [] : RichTextBlocks.Parse(html, c.NextListId);

    private static string? RawString(JsonElement? node) => node is { ValueKind: JsonValueKind.String } s ? s.GetString() : null;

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

    private static double? Num(JsonElement? node, string name) =>
        Prop(node, name) is { ValueKind: JsonValueKind.Number } v && v.TryGetDouble(out var n) ? n : null;
}
