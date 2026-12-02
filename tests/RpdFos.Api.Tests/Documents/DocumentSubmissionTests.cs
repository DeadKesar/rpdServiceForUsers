using System.Text.Json;
using RpdFos.Core.Data.Entities;
using RpdFos.Core.Documents;
using RpdFos.Core.DocumentTypes;
using Xunit;

namespace RpdFos.Api.Tests.Documents;

/// <summary>Условные разделы при отправке: видимый — хотя бы одна запись, скрытый — не проверяется (FR-TPL-14).</summary>
public class DocumentSubmissionTests
{
    private static readonly DocumentTypeRegistry Registry = new();
    private static readonly DocumentValidator Validator = new(Registry);
    private static readonly ValidationRuleSet Rules = new([], TimeProvider.System);
    private static readonly string Rpd = Registry.Get(DocumentTypeRegistry.Rpd).SchemaJson;

    [Theory]
    [InlineData(16, "exam", """{ "lab_works": [] }""", "/lab_works")]
    [InlineData(16, "exam", """{ "lab_works": [ { "number": "1", "title": "Работа", "hours": 4 } ] }""", null)]
    [InlineData(0, "exam", "{}", null)]                                      // лабораторных нет в плане — раздел скрыт
    [InlineData(0, "course_project", "{}", "/course_work")]
    [InlineData(0, "course_project", """{ "course_work": { "kind": "course_project" } }""", null)]
    [InlineData(0, "course_project", """{ "course_work": { "topics": [] } }""", "/course_work")]
    public void Visible_conditional_section_needs_a_record(int labHours, string controlType, string payload, string? missing)
    {
        var facts = Facts(new DisciplineSemesterDetails { Semester = 1, Lectures = 16, LabHours = labHours, ControlTypes = [controlType] });

        var errors = DocumentSubmission.Check(Rpd, JsonDocument.Parse(payload).RootElement, facts, Validator, Rules, Registry.FindSchema)
            .Where(e => e.Message == DocumentSubmission.EmptyVisibleSection).Select(e => e.Path);

        Assert.Equal(missing is null ? [] : [missing], errors);
    }

    [Fact]
    public void Hidden_section_errors_are_ignored()
    {
        // Курсового проекта нет в плане: даже неверное содержимое раздела не мешает отправке.
        var facts = Facts(new DisciplineSemesterDetails { Semester = 1, Lectures = 16, ControlTypes = ["exam"] });

        var errors = DocumentSubmission.Check(Rpd, JsonDocument.Parse("""{ "course_work": { "kind": "essay" } }""").RootElement,
            facts, Validator, Rules, Registry.FindSchema);

        Assert.DoesNotContain(errors, e => e.Path.StartsWith("/course_work"));
    }

    [Theory]
    // Раздел-объект с обязательными полями: ничего — «ни одного», одно из двух — часть, всё и без ошибок — выполнен.
    [InlineData("""{ "type": "object", "required": ["goals", "objectives"] }""", true, null, 2, SectionFill.Empty)]
    [InlineData("""{ "type": "object", "required": ["goals", "objectives"] }""", true, """{ "goals": "Цель" }""", 1, SectionFill.Incomplete)]
    [InlineData("""{ "type": "object", "required": ["goals", "objectives"] }""", true, """{ "goals": "Цель", "objectives": ["З"] }""", 0, SectionFill.Complete)]
    // Список: обязательный или условный — элемент сам список; записи есть, но ошибка правила — часть.
    [InlineData("""{ "type": "array" }""", true, "[]", 1, SectionFill.Empty)]
    [InlineData("""{ "type": "array", "x-visible-if": { "source": "parser.discipline.details", "any": "lab_hours" } }""", false, """[ { "hours": 4 } ]""", 1, SectionFill.Incomplete)]
    // Правило на разделе — обязательный элемент: без ошибок — выполнен, с ошибкой при начатом разделе — часть.
    [InlineData("""{ "type": "object", "x-validation-rule": "hours_match_curriculum" }""", false, """{ "total_hours": 108 }""", 0, SectionFill.Complete)]
    [InlineData("""{ "type": "object", "x-validation-rule": "hours_match_curriculum" }""", false, """{ "total_hours": 108 }""", 1, SectionFill.Incomplete)]
    [InlineData("""{ "type": "object", "x-validation-rule": "section_title_for_text" }""", false, null, 0, SectionFill.NotApplicable)]
    [InlineData("""{ "type": "object", "x-validation-rule": "section_title_for_text" }""", false, """{ "title": "", "text": "" }""", 0, SectionFill.NotApplicable)]
    [InlineData("""{ "type": "object", "x-validation-rule": "section_title_for_text" }""", false, """{ "text": "<p>Текст</p>" }""", 1, SectionFill.Incomplete)]
    [InlineData("""{ "type": "object", "x-validation-rule": "section_title_for_text" }""", false, """{ "title": "З", "text": "<p>Текст</p>" }""", 0, SectionFill.Complete)]
    // Обязательного нет: без ошибок — серый; необязательный пустой объект ничего не требует.
    [InlineData("""{ "type": "object", "properties": {} }""", false, null, 0, SectionFill.NotApplicable)]
    [InlineData("""{ "type": "object", "required": ["number"] }""", false, null, 0, SectionFill.NotApplicable)]
    public void Section_fill_counts_required_elements(string schema, bool requiredAtRoot, string? value, int errors, string expected)
    {
        var section = JsonDocument.Parse(schema).RootElement;
        JsonElement? payload = value is null ? null : JsonDocument.Parse(value).RootElement;

        Assert.Equal(expected, SectionFill.Of(true, errors, SectionFill.Required(section, requiredAtRoot, payload)));
    }

    private static DisciplineFacts Facts(params DisciplineSemesterDetails[] semesters) => new(
        new Discipline { Name = "Дисциплина", Code = "Б1.О.99", Semesters = [.. semesters] },
        new CurriculumPlan { Year = 2026 }, new StudyDirection(), new StudyProfile(), null, []);

    [Fact]
    public void Section_fill_treats_empty_rich_text_as_empty_and_image_as_filled()
    {
        const string schema = """
            {
              "type": "object",
              "required": ["body", "items"],
              "properties": {
                "body": { "type": "string", "x-ui-widget": "richtext" },
                "items": { "type": "array" }
              }
            }
            """;
        var section = JsonDocument.Parse(schema).RootElement;

        var emptyHtml = JsonDocument.Parse("""{ "body": "<p><br></p>" }""").RootElement;
        var emptyTable = JsonDocument.Parse("""{ "body": "<table><tbody><tr><td>&nbsp;</td></tr></tbody></table>" }""").RootElement;
        var imageOnly = JsonDocument.Parse("""{ "body": "<p><img src=\"/api/images/3f2b8c1e-6d4a-4f0e-9b7a-1c2d3e4f5a6b\"></p>", "items": ["x"] }""").RootElement;

        Assert.Equal(SectionFill.Empty, SectionFill.Of(true, 2, SectionFill.Required(section, true, emptyHtml)));
        Assert.Equal(SectionFill.Empty, SectionFill.Of(true, 2, SectionFill.Required(section, true, emptyTable)));
        Assert.Equal(SectionFill.Complete, SectionFill.Of(true, 0, SectionFill.Required(section, true, imageOnly)));

        const string optionalSectionSchema = """
            {
              "type": "object",
              "x-validation-rule": "section_title_for_text",
              "properties": {
                "title": { "type": "string" },
                "text": { "type": "string", "x-ui-widget": "richtext" }
              }
            }
            """;
        var optionalSection = JsonDocument.Parse(optionalSectionSchema).RootElement;
        var emptyOptional = JsonDocument.Parse("""{ "title": "", "text": "<table><tbody><tr><td>&nbsp;</td></tr></tbody></table>" }""").RootElement;
        Assert.Equal(SectionFill.NotApplicable, SectionFill.Of(true, 0, SectionFill.Required(optionalSection, false, emptyOptional)));
    }
}
