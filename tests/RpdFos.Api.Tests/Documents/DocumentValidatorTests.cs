using System.Text.Json;
using RpdFos.Core.Documents;
using RpdFos.Core.DocumentTypes;
using Xunit;

namespace RpdFos.Api.Tests.Documents;

/// <summary>Проверка содержимого документа по схеме шаблона (FR-VAL-01) в режимах черновика и отправки.</summary>
public class DocumentValidatorTests
{
    private static readonly DocumentTypeRegistry Registry = new();
    private static readonly DocumentValidator Validator = new(Registry);
    private static readonly string Rpd = Registry.Get(DocumentTypeRegistry.Rpd).SchemaJson;

    // Ошибки типов и форматов вместе с незаполненными обязательными полями.
    private const string Broken = """
        {
          "title_page": { "discipline_name": "Моделирование", "direction_code": "09.04", "academic_year": "2026" },
          "goals_and_objectives": { "goals": 123 },
          "hours_distribution": { "semesters": [ { "semester": 13, "lectures": -2, "control_types": ["zachet"] } ] },
          "competences": [ { "code": "ОПК-1", "indicators": [ { "code": "ОПК-1.1" } ] } ],
          "literature": { "internet_resources": [ { "title": "Сайт", "url": "не ссылка", "accessed_on": "31.12.2026" } ] }
        }
        """;

    [Fact]
    public void Draft_blocks_type_and_format_errors_but_not_missing_fields()
    {
        var errors = Validate(Rpd, Broken, ValidationMode.Draft);

        Assert.Equal(
        [
            ("/goals_and_objectives/goals", "Ожидается текст"),
            ("/hours_distribution/semesters/0/control_types/0", "Значение не из списка допустимых"),
            ("/hours_distribution/semesters/0/lectures", "Значение должно быть не меньше 0"),
            ("/hours_distribution/semesters/0/semester", "Значение должно быть не больше 12"),
            ("/literature/internet_resources/0/accessed_on", "Ожидается дата в формате ГГГГ-ММ-ДД"),
            ("/literature/internet_resources/0/url", "Ожидается адрес ссылки, например https://…"),
            ("/title_page/academic_year", "Неверный формат. Учебный год, например 2026/2027"),
            ("/title_page/direction_code", "Неверный формат")
        ], errors.Select(e => (e.Path, e.Message)));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{ "goals_and_objectives": { "goals": "Коротко", "objectives": [] } }""")]
    public void Unfilled_draft_is_saved(string payload) =>
        // Черновик сохраняется незаполненным: обязательность и полнота (minLength, minItems) не проверяются.
        Assert.Empty(Validate(Rpd, payload, ValidationMode.Draft));

    [Fact]
    public void Submit_also_requires_mandatory_and_complete_fields()
    {
        var errors = Validate(Rpd, Broken.Replace("\"goals\": 123", "\"goals\": \"Коротко\""), ValidationMode.Submit);

        // Обязательное поле — по месту самого поля, а не объекта, в котором его нет.
        Assert.Contains(new DocumentValidationError("/title_page/study_form", "Обязательное поле не заполнено"), errors);
        Assert.Contains(new DocumentValidationError("/competences/0/formulation", "Обязательное поле не заполнено"), errors);
        Assert.Contains(new DocumentValidationError("/thematic_plan", "Обязательное поле не заполнено"), errors);
        Assert.Contains(new DocumentValidationError("/goals_and_objectives/goals",
            "Слишком короткий текст: нужно не меньше 50 символов"), errors);
        // Ошибки форматов — и при отправке.
        Assert.Contains(errors, e => e.Path == "/title_page/direction_code");
    }

    [Theory]
    [InlineData(DocumentStatuses.UnderReview)]
    [InlineData(DocumentStatuses.Accepted)]
    [InlineData(DocumentStatuses.Approval, "/approval_sheet/department_protocol")]
    [InlineData(DocumentStatuses.Approved, "/approval_sheet/department_protocol")]
    public void Department_protocol_is_required_from_approval_on(string target, params string[] expected)
    {
        // x-required-for-status «с указанного статуса и дальше»: протокол заседания кафедры — к согласованию.
        var errors = Validate(Rpd, """{ "approval_sheet": { "developers": [] } }""", ValidationMode.Submit, target);

        Assert.Equal(expected, errors.Where(e => e.Message.StartsWith("Обязательно для перехода")).Select(e => e.Path));
    }

    [Fact]
    public void Protocol_needs_number_and_date_once_entered()
    {
        var errors = Validate(Rpd, """{ "approval_sheet": { "developers": [], "department_protocol": { "number": "5" } } }""",
            ValidationMode.Submit, DocumentStatuses.Approval);

        Assert.Contains(new DocumentValidationError("/approval_sheet/department_protocol/date", "Обязательное поле не заполнено"), errors);
        Assert.Contains(new DocumentValidationError("/approval_sheet/developers", "Добавьте хотя бы один элемент"), errors);
        Assert.DoesNotContain(errors, e => e.Path == "/approval_sheet/department_protocol");
    }

    [Fact]
    public void Correct_values_pass()
    {
        var payload = """
            {
              "title_page": { "direction_code": "09.04.04", "academic_year": "2026/2027" },
              "hours_distribution": { "semesters": [ { "semester": 2, "lectures": 16, "control_types": ["exam", "course_project"] } ] },
              "competences": [ { "code": "ПК-1", "indicators": [ { "code": "ПК-1.1.1" } ] } ],
              "literature": { "internet_resources": [ { "title": "ЭБС", "url": "https://e.lanbook.com/book/1", "accessed_on": "2026-12-31" } ] },
              "approval_sheet": {
                "developers": [ { "user_id": "6f1d3a2e-0c4b-4f5e-9a7d-2b8c1e0f4a93", "name_for_document": "И. О. Составитель", "position": "доцент" } ],
                "department_protocol": { "number": "5", "date": "2026-06-18" }
              }
            }
            """;

        Assert.Empty(Validate(Rpd, payload, ValidationMode.Draft));
    }

    [Fact]
    public void Developer_must_be_a_directory_record()
    {
        // Составитель — запись справочника сотрудников, а не произвольный текст.
        var errors = Validate(Rpd, """{ "approval_sheet": { "developers": [ { "user_id": "Иванов", "name_for_document": "И. И. Иванов" } ] } }""",
            ValidationMode.Draft);

        Assert.Equal([new DocumentValidationError("/approval_sheet/developers/0/user_id",
            "Ожидается запись справочника — выберите её из списка")], errors);
    }

    [Fact]
    public void Fos_title_page_is_checked_through_reference_to_rpd()
    {
        // Титул ФОС — $ref на схему РПД: ссылку разрешает реестр типов.
        var errors = Validate(Registry.Get(DocumentTypeRegistry.Fos).SchemaJson,
            """{ "title_page": { "direction_code": "09.04" } }""", ValidationMode.Draft);

        Assert.Equal([new DocumentValidationError("/title_page/direction_code", "Неверный формат")], errors);
    }

    [Theory]
    [InlineData(DocumentTypeRegistry.Rpd)]
    [InlineData(DocumentTypeRegistry.Fos)]
    public void Every_assertion_keyword_of_schema_has_message(string type)
    {
        // Валидатор сообщает только об известных утверждениях: новое ключевое слово в схеме — расширить список.
        // Условие if само ошибки не даёт (отказ условия — не отказ документа): его ветка then отказывает утверждением
        // внутри, например required у тестовой группы банка ФОС, и сообщает о нём это утверждение.
        string[] validation =
        [
            "type", "enum", "const", "pattern", "format", "minimum", "maximum", "exclusiveMinimum", "exclusiveMaximum",
            "multipleOf", "minLength", "maxLength", "minItems", "maxItems", "uniqueItems", "minContains", "maxContains",
            "required", "minProperties", "maxProperties", "dependentRequired", "additionalProperties",
            "unevaluatedProperties", "unevaluatedItems", "not", "oneOf", "anyOf", "contains", "propertyNames"
        ];
        var used = new HashSet<string>();
        Collect(Registry.Get(type).Schema, names: false);

        Assert.Contains("required", used);
        Assert.All(used, keyword => Assert.Contains(keyword, DocumentValidator.Assertions));

        void Collect(JsonElement node, bool names)
        {
            if (node.ValueKind == JsonValueKind.Array)
                foreach (var item in node.EnumerateArray()) Collect(item, false);
            if (node.ValueKind != JsonValueKind.Object) return;
            foreach (var p in node.EnumerateObject())
            {
                // Ключи внутри properties и $defs — имена полей и определений, а не ключевые слова.
                if (!names && validation.Contains(p.Name)) used.Add(p.Name);
                Collect(p.Value, !names && p.Name is "properties" or "$defs" or "patternProperties" or "dependentSchemas");
            }
        }
    }

    private static IReadOnlyList<DocumentValidationError> Validate(string schema, string payload, ValidationMode mode,
        string target = DocumentStatuses.UnderReview) =>
        Validator.Validate(schema, JsonDocument.Parse(payload).RootElement, mode, target);

    [Theory]
    [InlineData("<p><br></p>")]
    [InlineData("<p>&nbsp;</p>")]
    [InlineData("<table><tbody><tr><td>&nbsp;</td><td><br></td></tr></tbody></table>")]
    public void Empty_required_rich_text_is_treated_as_missing(string html)
    {
        var fos = Registry.Get(DocumentTypeRegistry.Fos).SchemaJson;
        var payload = $$"""
            { "task_bank": [ { "group": "Г1", "kind": "questions", "control_form": "intermediate", "tasks": [ { "number": 1, "text": {{JsonSerializer.Serialize(html)}} } ] } ] }
            """;

        var errors = Validate(fos, payload, ValidationMode.Submit)
            .Where(e => e.Path == "/task_bank/0/tasks/0/text").ToList();

        Assert.Equal([new DocumentValidationError("/task_bank/0/tasks/0/text", "Обязательное поле не заполнено")], errors);
    }

    [Fact]
    public void Required_rich_text_with_image_alone_passes()
    {
        var fos = Registry.Get(DocumentTypeRegistry.Fos).SchemaJson;
        const string payload = """
            { "task_bank": [ { "group": "Г1", "kind": "questions", "control_form": "intermediate", "tasks": [ { "number": 1, "text": "<p><img src=\"/api/images/3f2b8c1e-6d4a-4f0e-9b7a-1c2d3e4f5a6b\"></p>" } ] } ] }
            """;

        var errors = Validate(fos, payload, ValidationMode.Submit)
            .Where(e => e.Path.StartsWith("/task_bank/0/tasks/0", StringComparison.Ordinal));

        Assert.Empty(errors);
    }

    [Fact]
    public void Rich_text_min_length_is_checked_by_plain_text_not_markup()
    {
        // Разметка больше 50 символов, но простого текста меньше 50 — ошибка minLength.
        var shortWithMarkup = Validate(Rpd,
            """{ "goals_and_objectives": { "goals": "<p><strong>Коротко</strong></p><p><br></p><p><br></p><p><br></p><p><br></p>", "objectives": ["Задача дисциплины достаточно длинная"] } }""",
            ValidationMode.Submit);

        Assert.Contains(new DocumentValidationError("/goals_and_objectives/goals",
            "Слишком короткий текст: нужно не меньше 50 символов"), shortWithMarkup);

        // Пустой форматированный текст в обязательном поле с minLength — «Обязательное поле не заполнено».
        var emptyRich = Validate(Rpd,
            """{ "goals_and_objectives": { "goals": "<p><br></p>", "objectives": ["Задача дисциплины достаточно длинная"] } }""",
            ValidationMode.Submit);

        Assert.Contains(new DocumentValidationError("/goals_and_objectives/goals", "Обязательное поле не заполнено"), emptyRich);
        Assert.DoesNotContain(emptyRich, e => e.Path == "/goals_and_objectives/goals" && e.Message.StartsWith("Слишком короткий", StringComparison.Ordinal));

        // Ровно 50 символов текста внутри тегов — проходит.
        var ok = Validate(Rpd,
            $$"""{ "goals_and_objectives": { "goals": "<p><strong>{{new string('а', 50)}}</strong></p>", "objectives": ["Задача дисциплины достаточно длинная"] } }""",
            ValidationMode.Submit).Where(e => e.Path.StartsWith("/goals_and_objectives"));

        Assert.Empty(ok);
    }
}
