using System.Text.Json;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using DocumentFormat.OpenXml.Wordprocessing;
using RpdFos.Api.Tests.DocumentTypes;
using RpdFos.Core.Data.Entities;
using RpdFos.Core.Documents;
using RpdFos.Core.DocumentTypes;
using RpdFos.Core.Printing;
using Xunit;

namespace RpdFos.Api.Tests.Documents;

/// <summary>
/// Печать № занятия текстом в таблицах практических занятий и лабораторных работ (этап 7.1): «1–2», «4, 5» — как введено;
/// число из документа по прежнему шаблону печатается как раньше. Без базы: настоящая схема, сопоставление и файл шаблона v3.
/// Неделя семестра в таблице «Разделы дисциплины» — в <see cref="PartitionPrintingTests"/>.
/// </summary>
public class WeekAndClassNumberPrintingTests
{
    private static readonly DocumentTypeRegistry Registry = new();

    // В плане есть практические и лабораторные занятия: таблицы печатаются, а не заменяются заглушкой.
    private static readonly DisciplineFacts Facts = new(
        new Discipline
        {
            Name = "Дисциплина",
            Semesters = [new DisciplineSemesterDetails { Semester = 1, Lectures = 16, Practice = 16, LabHours = 16, ControlTypes = ["exam"] }]
        },
        new CurriculumPlan(), new StudyDirection(), new StudyProfile(), null, []);

    private static Body Print(string payloadJson)
    {
        var rpd = Registry.Get(DocumentTypeRegistry.Rpd);
        var payload = JsonDocument.Parse(payloadJson).RootElement;
        var context = new PrintContext(payload, rpd.Schema, Registry.FindSchema, Facts, new SignatoryReport([], []), 2026,
            DocumentMetadata.Hidden(rpd.Schema, DocumentSemesters.Of(payload, Facts), Registry.FindSchema));
        var result = DocxGenerator.Generate(DocxBookmarksTests.Template(DocxBookmarksTests.Rpd), rpd.PrintMapping, context);

        var document = WordprocessingDocument.Open(new MemoryStream(result.Content), false);
        Assert.Empty(new OpenXmlValidator(FileFormatVersions.Office2019).Validate(document).Select(e => $"{e.Path?.XPath}: {e.Description}"));
        return document.MainDocumentPart!.Document!.Body!;
    }

    // Строки данных таблицы занятий — после шапки; в последней — «Итого:».
    private static List<List<string>> Rows(Body body, string title)
    {
        var table = body.Descendants<Table>().Single(t => t.InnerText.Contains(title) && t.InnerText.Contains("Итого:"));
        return table.Elements<TableRow>().Skip(1).Select(r => r.Elements<TableCell>().Select(c => c.InnerText).ToList()).ToList();
    }

    [Fact]
    public void Thematic_plan_prints_sums_by_selected_topic_instead_of_stale_practice_hours()
    {
        var body = Print("""
            { "thematic_plan": [
                { "section_number": 1, "section_title": "Введение", "semester": 1, "topic_title": "Введение", "hours": { "practice": 7 } },
                { "section_number": 2, "section_title": "Модели", "semester": 1, "topic_title": "Методы", "hours": { "practice": 7 },
                  "topic_id": "566f7136-c855-40ae-bf36-71290773fbe2" },
                { "section_number": 2, "section_title": "Модели", "semester": 1, "topic_title": "Выводы", "hours": { "practice": 2 },
                  "topic_id": "d082d967-0e14-486e-b9a4-f5ca8c723e02" } ],
              "practical_classes": [
                { "number": "1–3", "section_number": 1, "title": "Основы", "hours": 6 },
                { "number": "4", "section_number": 2, "title": "Метод 1", "hours": 2, "topic_id": "566f7136-c855-40ae-bf36-71290773fbe2" },
                { "number": "5–6", "section_number": 2, "title": "Итоги", "hours": 4, "topic_id": "d082d967-0e14-486e-b9a4-f5ca8c723e02" },
                { "number": "7–8", "section_number": 2, "title": "Метод 2", "hours": 4, "topic_id": "566f7136-c855-40ae-bf36-71290773fbe2" } ] }
            """);

        var table = body.Descendants<Table>().Single(t => t.InnerText.Contains("Раздел дисциплины"));
        Assert.Equal(["6", "10", "16", "16"], PartitionPrintingTests.Rows(table).Select(row => row[6]));
        Assert.Equal(["6", "2", "4", "4", "16"], Rows(body, "Метод 1").Select(row => row[3]));
    }

    [Fact]
    public void Class_numbers_are_printed_as_entered_in_both_tables()
    {
        var body = Print("""
            { "practical_classes": [
                { "number": "1–2", "title": "Построение модели", "hours": 8, "section_number": 1, "control_form": "Отчёт" },
                { "number": "3", "title": "Анализ модели", "hours": 8, "section_number": 2 } ],
              "lab_works": [
                { "number": "4, 5", "title": "Исследование модели", "hours": 10 },
                { "number": "6-7", "title": "Оптимизация модели", "hours": 6 } ] }
            """);

        // № | раздел | тема | часы | форма контроля
        Assert.Equal(
            [
                ["1–2", "1", "Построение модели", "8", "Отчёт"],
                ["3", "2", "Анализ модели", "8", ""],
                ["", "", "Итого:", "16", ""]
            ],
            Rows(body, "Построение модели"));
        Assert.Equal(
            [
                ["4, 5", "", "Исследование модели", "10", ""],
                ["6-7", "", "Оптимизация модели", "6", ""],
                ["", "", "Итого:", "16", ""]
            ],
            Rows(body, "Исследование модели"));
    }

    [Fact]
    public void Integer_number_of_a_document_by_a_former_template_is_printed_as_before()
    {
        var body = Print("""
            { "lab_works": [ { "number": 1, "title": "Исследование модели", "hours": 8 }, { "number": 2, "title": "Оптимизация модели", "hours": 8 } ] }
            """);

        Assert.Equal(["1", "2", ""], Rows(body, "Исследование модели").Select(r => r[0]));
    }
}
