using System.Text.Json;
using Microsoft.Extensions.Options;
using RpdFos.Core.Data.Entities;
using RpdFos.Core.Documents;
using RpdFos.Core.DocumentTypes;
using Xunit;

namespace RpdFos.Api.Tests.Documents;

/// <summary>Правила проверки РПД (этап 5, B2): часы тем против плана, покрытие компетенций, возраст литературы.</summary>
public class ValidationRulesTests
{
    private static readonly DocumentTypeRegistry Registry = new();
    private static readonly DocumentValidator Validator = new(Registry);
    private static readonly string Rpd = Registry.Get(DocumentTypeRegistry.Rpd).SchemaJson;
    private static readonly DateTimeOffset Now = new(2026, 10, 21, 12, 0, 0, TimeSpan.Zero);

    private static readonly IValidationRule[] All =
    [
        new TopicHoursMatchTotal(), new CompetencesMatchMatrix(),
        new LiteratureMainRecent(Options.Create(new ValidationRuleSettings { LiteratureMaxAgeYears = 10 })),
        new SelfStudyKindsMatchPlan(), new LiteratureYearNotFuture(), new HoursMatchCurriculum(), new ClassHoursMatchTotal(),
        new UniqueCompetenceCodes(), new AllIndicatorsCovered(), Count(3)
    ];

    private static LiteratureMainCount Count(int min) => new(Options.Create(new ValidationRuleSettings { LiteratureMainMin = min }));

    // План: два семестра — часы складываются.
    private static readonly DisciplineFacts Facts = new(
        new Discipline
        {
            Name = "Дисциплина", Code = "Б1.О.99",
            Semesters =
            [
                new DisciplineSemesterDetails { Semester = 1, Lectures = 16, Practice = 16, SelfStudy = 40 },
                new DisciplineSemesterDetails { Semester = 2, Lectures = 8, LabHours = 16, SelfStudy = 20 }
            ]
        },
        new CurriculumPlan { Year = 2026 }, new StudyDirection(), new StudyProfile(), null,
        [
            Competence("УК-1", "УК-1.1", "УК-1.2"),
            Competence("ОПК-2", "ОПК-2.1"),
            Competence("ПК-3") // без индикаторов в списке компетенций — выбрать нечего, правило её не требует
        ]);

    [Fact]
    public void Topic_hours_match_plan_by_kind()
    {
        var plan = """
            [ { "hours": { "lectures": 20, "practice": 16, "lab_hours": 16, "self_study": 30 } },
              { "hours": { "lectures": 4, "self_study": 30 } } ]
            """;

        Assert.Empty(Run(new TopicHoursMatchTotal(), plan));
    }

    [Fact]
    public void Topic_hours_mismatch_names_kind_and_both_sums()
    {
        var plan = """[ { "hours": { "lectures": 12, "practice": 16, "lab_hours": 16, "self_study": 60 } } ]""";

        Assert.Equal(
            [new DocumentValidationError("/thematic_plan", "Лекции: по темам 12 ч, по распределению часов 24 ч")],
            Run(new TopicHoursMatchTotal(), plan, "/thematic_plan"));
    }

    [Fact]
    public void Self_study_kinds_add_up_to_plan_in_each_semester()
    {
        var hours = """
            { "self_study_kinds": [
                { "kind": "написание реферата", "form_code": "Р", "hours": [ { "semester": 1, "hours": 10 } ] },
                { "kind": "самоподготовка", "hours": [ { "semester": 1, "hours": 30 }, { "semester": 2, "hours": 20 } ] } ] }
            """;

        Assert.Empty(Run(new SelfStudyKindsMatchPlan(), hours, "/hours_distribution"));
    }

    [Fact]
    public void Topic_hours_by_semester_catch_shift_between_semesters()
    {
        // Общая сумма верна (лекций 24 = 16 + 8), но 4 часа лекций 2-го семестра записаны в тему 1-го.
        var plan = """
            [ { "semester": 1, "hours": { "lectures": 20, "practice": 16, "self_study": 40 } },
              { "semester": 2, "hours": { "lectures": 4, "lab_hours": 16, "self_study": 20 } } ]
            """;

        Assert.Equal(
            [
                new DocumentValidationError("/thematic_plan", "1 семестр: Лекции: по темам 20 ч, по распределению часов 16 ч"),
                new DocumentValidationError("/thematic_plan", "2 семестр: Лекции: по темам 4 ч, по распределению часов 8 ч")
            ],
            Run(new TopicHoursMatchTotal(), plan, "/thematic_plan"));
        // Прежняя схема — тем без семестра: та же раскладка проходит общей суммой.
        Assert.Empty(Run(new TopicHoursMatchTotal(), plan.Replace("\"semester\": 1, ", "").Replace("\"semester\": 2, ", ""), "/thematic_plan"));
    }

    [Fact]
    public void Topic_in_semester_the_discipline_lacks_is_an_error()
    {
        var plan = """
            [ { "semester": 1, "hours": { "lectures": 16, "practice": 16, "self_study": 40 } },
              { "semester": 2, "hours": { "lectures": 8, "lab_hours": 16, "self_study": 20 } },
              { "semester": 3, "hours": { } } ]
            """;

        Assert.Equal([new DocumentValidationError("/thematic_plan/2/semester", "Тема в 3 семестре, а у дисциплины такого семестра нет")],
            Run(new TopicHoursMatchTotal(), plan, "/thematic_plan"));
    }

    [Fact]
    public void Hours_rows_must_add_up_to_credits_as_warning()
    {
        // 1 семестр сходится (48 + 36 + 24 = 3 × 36), во 2-м контактная работа не уменьшена вслед за лабораторными.
        var hours = """
            { "semesters": [
                { "semester": 1, "contact_hours": 48, "control": 36, "self_study": 24, "credits": 3 },
                { "semester": 2, "contact_hours": 48, "control": 0, "self_study": 40, "credits": 2 } ] }
            """;

        var warning = Assert.Single(Run(new HoursMatchCurriculum(), hours, "/hours_distribution"));
        Assert.Equal(new DocumentValidationError("/hours_distribution/semesters/1",
            "2 семестр: контактная работа 48 + контроль 0 + самостоятельная работа 40 = 88 ч, а 2 з. е. × 36 = 72 ч",
            IssueLevels.Warning), warning);
        Assert.Equal(IssueLevels.Warning, new HoursMatchCurriculum().Level);
    }

    [Fact]
    public void Zero_credit_discipline_hours_match_plan_semester_hours()
    {
        // Электив по физической культуре: 0 з. е., часы по плану — 24 контактных + 30 СР в семестре.
        var facts = Facts with
        {
            Discipline = new Discipline
            {
                Name = "Прикладная физическая культура", Code = "Б1.В.ДВ.01.01", TotalCredits = 0, TotalHours = 108,
                Semesters =
                [
                    new DisciplineSemesterDetails { Semester = 1, Practice = 24, ContactHours = 24, SelfStudy = 30 },
                    new DisciplineSemesterDetails { Semester = 2, Practice = 24, ContactHours = 24, SelfStudy = 30 }
                ]
            }
        };
        var hours = """
            { "semesters": [
                { "semester": 1, "contact_hours": 24, "control": 0, "self_study": 30, "credits": 0 },
                { "semester": 2, "contact_hours": 24, "control": 0, "self_study": 34, "credits": 0 } ] }
            """;

        var warning = Assert.Single(new HoursMatchCurriculum()
            .Check(new RuleContext("/hours_distribution", JsonDocument.Parse(hours).RootElement, default, facts, Now)));
        Assert.Equal(new DocumentValidationError("/hours_distribution/semesters/1",
            "2 семестр: контактная работа 24 + контроль 0 + самостоятельная работа 34 = 58 ч, а по плану 54 ч (дисциплина без з. е.)",
            IssueLevels.Warning), warning);
    }

    [Fact]
    public void Self_study_kinds_mismatch_names_semester_and_both_sums()
    {
        // Во втором семестре видов нет вовсе, а в третьем у дисциплины нет занятий.
        var hours = """
            { "self_study_kinds": [ { "kind": "самоподготовка", "hours": [ { "semester": 1, "hours": 36 }, { "semester": 3, "hours": 4 } ] } ] }
            """;

        Assert.Equal(
            [
                new DocumentValidationError("/hours_distribution/self_study_kinds", "1 семестр: по видам 36 ч, по распределению часов 40 ч"),
                new DocumentValidationError("/hours_distribution/self_study_kinds", "2 семестр: по видам 0 ч, по распределению часов 20 ч"),
                new DocumentValidationError("/hours_distribution/self_study_kinds",
                    "3 семестр: по видам 4 ч, а у дисциплины такого семестра нет")
            ],
            Run(new SelfStudyKindsMatchPlan(), hours, "/hours_distribution"));
        // Без видов вовсе — тоже расхождение: правило висит на трудоёмкости, она в документе всегда есть.
        Assert.Equal(2, Run(new SelfStudyKindsMatchPlan(), "{}", "/hours_distribution").Count);
    }

    [Fact]
    public void Every_matrix_competence_needs_an_own_indicator()
    {
        var competences = """
            [ { "code": "УК-1", "indicators": [ { "code": "УК-1.1" }, { "code": "ОПК-2.1" } ] },
              { "code": "ПК-9", "indicators": [ { "code": "ПК-9.1" } ] } ]
            """;

        Assert.Equal(
            [
                new DocumentValidationError("/competences", "ОПК-2: не выбран ни один индикатор"),
                new DocumentValidationError("/competences/0/indicators/1", "Индикатор ОПК-2.1 не относится к компетенции УК-1"),
                new DocumentValidationError("/competences/1", "Компетенции ПК-9 нет в матрице компетенций дисциплины")
            ],
            Run(new CompetencesMatchMatrix(), competences, "/competences"));
    }

    [Fact]
    public void Matrix_competences_with_own_indicators_pass()
    {
        var competences = """
            [ { "code": "УК-1", "indicators": [ { "code": "УК-1.2" } ] },
              { "code": "ОПК-2", "indicators": [ { "code": "ОПК-2.1" } ] } ]
            """;

        Assert.Empty(Run(new CompetencesMatchMatrix(), competences));
    }

    [Fact]
    public void Old_main_literature_is_a_warning()
    {
        var rule = All[2];
        var main = """[ { "citation": "старый учебник", "year": 2010 }, { "citation": "новый", "year": 2020 }, { "citation": "без года" } ]""";

        Assert.Equal(
            [new DocumentValidationError("/literature/main/0", "Издание 2010 года — старше 10 лет", IssueLevels.Warning)],
            Run(rule, main, "/literature/main"));
    }

    [Fact]
    public void Fundamental_edition_is_not_too_old()
    {
        var main = """[ { "citation": "классический учебник", "year": 1965, "fundamental": true }, { "citation": "старый", "year": 1965 } ]""";

        Assert.Equal(["/literature/main/1"], Run(All[2], main, "/literature/main").Select(e => e.Path));
    }

    [Fact]
    public void Future_year_is_an_error_checked_on_save()
    {
        var rule = new LiteratureYearNotFuture();
        var items = $$"""[ { "citation": "этого года", "year": {{Now.Year}} }, { "citation": "будущего", "year": {{Now.Year + 1}} } ]""";

        Assert.True(rule.OnSave);
        Assert.Equal(
            [new DocumentValidationError("/literature/additional/1/year", $"Год издания {Now.Year + 1} — позже текущего ({Now.Year})")],
            Run(rule, items, "/literature/additional"));
        // При сохранении реестр вызывает только такие правила: предупреждение о возрасте и сверка часов ждут отправки.
        var payload = JsonDocument.Parse($$"""
            { "thematic_plan": [ { "hours": { "lectures": 1 } } ],
              "literature": { "main": [ { "citation": "Учебник", "year": 1990 } ], "additional": {{items}} } }
            """).RootElement;
        var onSave = new ValidationRuleSet(All, TimeProvider.System).Run(JsonDocument.Parse(Rpd).RootElement, payload, Facts,
            Registry.FindSchema, new HashSet<string>(), onSave: true);
        Assert.Equal(["/literature/additional/1/year"], onSave.Select(e => e.Path));
    }

    [Fact]
    public void Full_check_runs_rules_from_schema_with_their_levels()
    {
        // Схема РПД привязывает правила к полям; предупреждение отправку не блокирует.
        var year = DateTime.Today.Year;
        var payload = $$"""
            {
              "hours_distribution": { "self_study_kinds": [ { "kind": "самоподготовка", "hours": [ { "semester": 1, "hours": 40 } ] } ] },
              "thematic_plan": [ { "hours": { "lectures": 1 } } ],
              "competences": [ { "code": "УК-1", "indicators": [ { "code": "УК-1.1" } ] } ],
              "literature": { "main": [ { "citation": "Учебник по моделированию систем", "year": {{year - 30}} } ] }
            }
            """;

        var issues = DocumentSubmission.Check(Rpd, JsonDocument.Parse(payload).RootElement, Facts, Validator,
            new ValidationRuleSet(All, TimeProvider.System), Registry.FindSchema);

        Assert.Contains(issues, i => i is { Path: "/thematic_plan", Level: IssueLevels.Error } && i.Message.StartsWith("Лекции"));
        Assert.Contains(issues, i => i is { Path: "/competences", Level: IssueLevels.Error } && i.Message.StartsWith("ОПК-2"));
        Assert.Contains(issues, i => i is { Path: "/literature/main/0", Level: IssueLevels.Warning });
        Assert.Contains(issues, i => i is { Path: "/hours_distribution/self_study_kinds", Level: IssueLevels.Error } && i.Message.Contains("2 семестр"));
    }

    [Fact]
    public void Practice_hours_must_match_each_semester_even_if_the_total_matches()
    {
        var rules = new ValidationRuleSet(All, TimeProvider.System);
        var schema = JsonDocument.Parse(Rpd).RootElement;
        JsonElement Payload(int section) => JsonDocument.Parse($$"""
            { "thematic_plan": [
                { "section_number": 1, "semester": 1, "hours": { "lectures": 16, "self_study": 40, "practice": 7 } },
                { "section_number": 2, "semester": 2, "hours": { "lectures": 8, "self_study": 20, "lab_hours": 16, "practice": 9 } } ],
              "practical_classes": [
                { "number": "1", "section_number": 1, "hours": 10 },
                { "number": "2", "section_number": {{section}}, "hours": 6 } ] }
            """).RootElement;

        // Все 16 часов приходятся на первый семестр. Старое распределение 7 + 9 в темах не учитывается.
        Assert.DoesNotContain(rules.Run(schema, Payload(1), Facts, Registry.FindSchema, new HashSet<string>()),
            e => e.Path.StartsWith("/thematic_plan") || e.Path.StartsWith("/practical_classes"));
        var errors = rules.Run(schema, Payload(2), Facts, Registry.FindSchema, new HashSet<string>())
            .Where(e => e.Path.StartsWith("/practical_classes") && e.Level == IssueLevels.Error).ToList();
        Assert.Contains(errors, e => e.Message.Contains("1 семестр") && e.Message.Contains("10") && e.Message.Contains("16"));
        Assert.Contains(errors, e => e.Message.Contains("2 семестр") && e.Message.Contains("6"));
        Assert.DoesNotContain(rules.Run(schema, Payload(2), Facts, Registry.FindSchema, new HashSet<string>(), onSave: true),
            e => e.Path.StartsWith("/practical_classes"));
    }

    [Fact]
    public void Practice_in_a_section_with_multiple_topics_requires_an_unambiguous_link()
    {
        var payload = JsonDocument.Parse("""
            { "thematic_plan": [
                { "section_number": 1, "semester": 1, "topic_id": "566f7136-c855-40ae-bf36-71290773fbe2" },
                { "section_number": 1, "semester": 1, "topic_id": "d082d967-0e14-486e-b9a4-f5ca8c723e02" } ],
              "practical_classes": [ { "number": "1", "section_number": 1, "hours": 16 } ] }
            """).RootElement;
        var context = new RuleContext("/practical_classes", payload.GetProperty("practical_classes"), payload, Facts, Now);

        Assert.Contains(new ClassHoursMatchTotal().Check(context),
            e => e.Path.StartsWith("/practical_classes/0") && e.Level == IssueLevels.Error);
    }

    [Fact]
    public void Class_tables_match_document_hours_of_their_kind()
    {
        // По плану: практических 16 ч (1 семестр), лабораторных 16 ч (2 семестр).
        var rule = new ClassHoursMatchTotal();

        Assert.Empty(Run(rule, """[ { "hours": 10 }, { "hours": 6 } ]""", "/practical_classes"));
        Assert.Equal([new DocumentValidationError("/lab_works", "Лабораторные работы: по таблице 12 ч, по распределению часов 16 ч")],
            Run(rule, """[ { "hours": 8 }, { "hours": 4 } ]""", "/lab_works"));
    }

    [Fact]
    public void Class_hours_do_not_depend_on_the_form_of_the_number()
    {
        // № занятия — текст (этап 7.1): одна работа на несколько занятий, «1–2», сумму часов не меняет — суммируются строки.
        var rule = new ClassHoursMatchTotal();

        Assert.Empty(Run(rule, """[ { "number": "1–2", "hours": 10 }, { "number": "3", "hours": 6 } ]""", "/practical_classes"));
        Assert.Equal([new DocumentValidationError("/lab_works", "Лабораторные работы: по таблице 12 ч, по распределению часов 16 ч")],
            Run(rule, """[ { "number": "1, 2", "hours": 8 }, { "number": "4", "hours": 4 } ]""", "/lab_works"));
    }

    [Fact]
    public void Class_hours_rule_is_only_in_new_schema()
    {
        // Таблица лабораторных на 4 ч из 16: в новой схеме — ошибка правила, в снимке схемы прежнего шаблона правила нет.
        var payload = JsonDocument.Parse("""{ "lab_works": [ { "number": 1, "title": "Модель", "hours": 4 } ] }""").RootElement;
        var rules = new ValidationRuleSet(All, TimeProvider.System);
        var old = Rpd.Replace("\"x-validation-rule\": \"class_hours_match_total\",", "");

        Assert.Contains(rules.Run(JsonDocument.Parse(Rpd).RootElement, payload, Facts, Registry.FindSchema, new HashSet<string>()),
            e => e.Path == "/lab_works");
        Assert.DoesNotContain(rules.Run(JsonDocument.Parse(old).RootElement, payload, Facts, Registry.FindSchema, new HashSet<string>()),
            e => e.Path == "/lab_works");
    }

    [Fact]
    public void Repeated_competence_code_is_an_error_at_the_repeat()
    {
        var competences = """
            [ { "code": "УК-1", "indicators": [] }, { "code": "ОПК-2", "indicators": [] }, { "code": "УК-1", "indicators": [] } ]
            """;

        var rule = new UniqueCompetenceCodes();
        Assert.Equal(IssueLevels.Error, rule.Level);
        Assert.Equal([new DocumentValidationError("/competences/2", "Код компетенции УК-1 повторяется")],
            Run(rule, competences, "/competences"));
        Assert.Empty(Run(rule, competences.Replace("\"УК-1\", \"indicators\": [] } ]", "\"ПК-3\", \"indicators\": [] } ]"), "/competences"));
    }

    [Fact]
    public void Repeated_competence_code_is_blocked_at_submission_and_checked_per_list_in_fos()
    {
        // РПД: правило стоит в схеме у списка компетенций — повтор есть среди ошибок полной проверки.
        var payload = JsonDocument.Parse("""
            { "competences": [ { "code": "УК-1", "indicators": [ { "code": "УК-1.1" } ] }, { "code": "УК-1", "indicators": [ { "code": "УК-1.2" } ] } ] }
            """).RootElement;
        var rules = new ValidationRuleSet(All, TimeProvider.System);
        var issues = rules.Run(JsonDocument.Parse(Rpd).RootElement, payload, Facts, Registry.FindSchema, new HashSet<string>());
        Assert.Contains(issues, i => i is { Rule: "unique_competence_codes", Path: "/competences/1", Level: IssueLevels.Error });
        Assert.True(DocumentSubmission.HasErrors(issues));

        // ФОС: списки снимка и разделов паспорта; один код в разных разделах паспорта — не повтор.
        var fos = """
            { "competences": [ { "code": "УК-1" }, { "code": "УК-1" } ],
              "sections": [ { "number": 1, "competence_codes": [ "УК-1", "ОПК-2", "ОПК-2" ] }, { "number": 2, "competence_codes": [ "УК-1" ] } ] }
            """;
        Assert.Equal(["/linked_rpd/competences/1", "/linked_rpd/sections/0/competence_codes/2"],
            Run(new UniqueCompetenceCodes(), fos, "/linked_rpd").Select(e => e.Path));
        Assert.Empty(Run(new UniqueCompetenceCodes(),
            """{ "sections": [ { "competence_codes": [ "УК-1" ] }, { "competence_codes": [ "УК-1" ] } ] }""", "/passport"));
        Assert.Equal(["/passport/sections/0/competence_codes/1"],
            Run(new UniqueCompetenceCodes(), """{ "sections": [ { "competence_codes": [ "УК-1", "УК-1" ] } ] }""", "/passport").Select(e => e.Path));
    }

    [Fact]
    public void Chosen_indicator_without_a_topic_is_a_warning_listing_codes()
    {
        var payload = JsonDocument.Parse("""
            { "competences": [ { "code": "УК-1", "indicators": [ { "code": "УК-1.1" }, { "code": "УК-1.2" } ] },
                               { "code": "ОПК-2", "indicators": [ { "code": "ОПК-2.1" } ] } ] }
            """).RootElement;
        var plan = """[ { "competence_indicators": [ "УК-1.1" ] }, { "competence_indicators": [] }, { } ]""";
        var rule = new AllIndicatorsCovered();

        var warning = Assert.Single(rule.Check(new RuleContext("/thematic_plan", JsonDocument.Parse(plan).RootElement, payload, Facts, Now)));
        Assert.Equal(new DocumentValidationError("/thematic_plan",
            "Индикаторы, которых нет ни в одной теме тематического плана: УК-1.2, ОПК-2.1", IssueLevels.Warning), warning);
        Assert.Equal(IssueLevels.Warning, rule.Level);
    }

    [Fact]
    public void Covered_indicators_and_empty_choice_give_no_warning()
    {
        var chosen = JsonDocument.Parse("""{ "competences": [ { "code": "УК-1", "indicators": [ { "code": "УК-1.1" } ] }, { "code": "ПК-3", "indicators": [] } ] }""").RootElement;
        var covered = JsonDocument.Parse("""[ { "competence_indicators": [ "УК-1.1", "УК-1.1" ] } ]""").RootElement;

        Assert.Empty(new AllIndicatorsCovered().Check(new RuleContext("/thematic_plan", covered, chosen, Facts, Now)));
        // Индикаторы не выбраны — покрывать нечего (выбор требует competences_match_matrix).
        Assert.Empty(new AllIndicatorsCovered().Check(new RuleContext("/thematic_plan", JsonDocument.Parse("[]").RootElement,
            JsonDocument.Parse("""{ "competences": [ { "code": "УК-1", "indicators": [] } ] }""").RootElement, Facts, Now)));
    }

    [Fact]
    public void Main_literature_below_minimum_is_a_warning_and_the_minimum_is_a_setting()
    {
        var two = """[ { "citation": "Первый учебник по теме" }, { "citation": "Второй учебник по теме" } ]""";

        var warning = Assert.Single(Run(All[^1], two, "/literature/main"));
        Assert.Equal(new DocumentValidationError("/literature/main",
            "В основной литературе 2 записи, а по Положению о рабочих программах нужно не меньше 3", IssueLevels.Warning), warning);
        Assert.Equal(IssueLevels.Warning, All[^1].Level);
        Assert.Empty(Run(Count(2), two, "/literature/main"));
        Assert.Contains("1 запись", Run(Count(3), """[ { "citation": "Единственный учебник" } ]""", "/literature/main").Single().Message);
        Assert.Contains("0 записей", Run(Count(3), "[]", "/literature/main").Single().Message);
    }

    [Fact]
    public void Document_without_violations_has_no_catalog_issues()
    {
        var payload = JsonDocument.Parse("""
            { "competences": [ { "code": "УК-1", "indicators": [ { "code": "УК-1.1" } ] }, { "code": "ОПК-2", "indicators": [ { "code": "ОПК-2.1" } ] } ],
              "thematic_plan": [ { "competence_indicators": [ "УК-1.1", "ОПК-2.1" ] } ],
              "literature": { "main": [ { "citation": "Учебник номер один" }, { "citation": "Учебник номер два" }, { "citation": "Учебник номер три" } ] } }
            """).RootElement;
        var names = new[] { "unique_competence_codes", "all_indicators_covered", "literature_main_count" };

        var issues = new ValidationRuleSet(All, TimeProvider.System)
            .Run(JsonDocument.Parse(Rpd).RootElement, payload, Facts, Registry.FindSchema, new HashSet<string>());
        Assert.DoesNotContain(issues, i => names.Contains(i.Rule));
    }

    [Fact]
    public void Catalog_rules_apply_only_where_the_schema_snapshot_names_them()
    {
        // Прежний шаблон без имени правила в снимке схемы его не получает; с именем — получает без перевыпуска шаблона.
        var payload = JsonDocument.Parse("""{ "literature": { "main": [ { "citation": "Единственный учебник" } ] } }""").RootElement;
        var rules = new ValidationRuleSet(All, TimeProvider.System);
        var old = Rpd.Replace("\"literature_main_count\", ", "");

        Assert.Contains(rules.Run(JsonDocument.Parse(Rpd).RootElement, payload, Facts, Registry.FindSchema, new HashSet<string>()),
            i => i.Rule == "literature_main_count");
        Assert.DoesNotContain(rules.Run(JsonDocument.Parse(old).RootElement, payload, Facts, Registry.FindSchema, new HashSet<string>()),
            i => i.Rule == "literature_main_count");
    }

    [Fact]
    public void Implemented_rules_are_named_in_catalog()
    {
        // Реализации — подмножество каталога; правила каталога без реализации пропускаются при проверке.
        var implemented = new ValidationRuleSet(All, TimeProvider.System).Names;

        Assert.Subset(ValidationRules.Names.ToHashSet(), implemented.ToHashSet());
    }

    private static List<DocumentValidationError> Run(IValidationRule rule, string json, string path = "/x") =>
        rule.Check(new RuleContext(path, JsonDocument.Parse(json).RootElement, default, Facts, Now)).ToList();

    private static CompetenceCandidate Competence(string code, params string[] indicators) =>
        new(Guid.NewGuid(), code, $"Формулировка {code}", CompetenceCategories.Universal,
            indicators.Select(i => new IndicatorCandidate(Guid.NewGuid(), i, $"Индикатор {i}", "")).ToList());
}
