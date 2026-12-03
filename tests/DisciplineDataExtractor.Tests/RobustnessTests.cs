using System.IO.Compression;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Xunit;

namespace DisciplineDataExtractor.Tests;

/// <summary>Ошибки — списком, а не исключениями; разборы не делят состояние.</summary>
public class RobustnessTests
{
    [Fact]
    public void Broken_file_is_an_error_and_other_files_are_still_read()
    {
        var input = Fixtures.Input() with { Plan = new SourceFile("plan.xlsx", "это не xlsx"u8.ToArray()) };

        var result = new DataExtractor().Extract(input);

        Assert.Contains(result.Issues, i => i is { Severity: IssueSeverity.Error, File: "plan.xlsx" } && i.Message.StartsWith("Файл не прочитан"));
        Assert.Empty(result.Disciplines);
        Assert.Equal(17, result.Competences.Count);
        Assert.Empty(result.Matrix); // без плана сопоставлять не с чем — и это тоже ошибка в списке
        Assert.Contains(result.Issues, i => i.File == Fixtures.CompetenceMatrix && i.Severity == IssueSeverity.Error);
    }

    [Fact]
    public void Wrong_file_in_slot_is_reported()
    {
        // Список компетенций вместо матрицы: таблиц матрицы в нём нет.
        var input = Fixtures.Input() with { CompetenceMatrix = Fixtures.File(Fixtures.CompetenceList) };

        var result = new DataExtractor().Extract(input);

        Assert.Empty(result.Matrix);
        Assert.Contains(result.Issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("матрицы"));
    }

    [Fact]
    public void Office_archive_with_too_many_entries_is_rejected()
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            for (var i = 0; i <= OfficeArchive.MaxEntries; i++)
                archive.CreateEntry($"{i}.txt");

        var error = Assert.Throws<InvalidDataException>(() => OfficeArchive.Check(buffer.ToArray()));
        Assert.Contains("записей", error.Message);
    }

    [Fact]
    public void Office_archive_over_the_expansion_limit_is_rejected()
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var entry = archive.CreateEntry("sample.txt", CompressionLevel.Fastest).Open();
            var block = new byte[1024 * 1024];
            for (long size = 0; size <= OfficeArchive.MaxExpandedBytes; size += block.Length)
                entry.Write(block);
        }
        var error = Assert.Throws<InvalidDataException>(() => OfficeArchive.Check(buffer.ToArray()));
        Assert.Contains("Размер распакованного архива", error.Message);
    }

    [Fact]
    public void Matrix_with_an_out_of_range_grid_span_is_reported()
    {
        using var buffer = new MemoryStream();
        var input = Fixtures.Input();
        buffer.Write(input.CompetenceMatrix.Content);
        buffer.Position = 0;
        using (var doc = WordprocessingDocument.Open(buffer, true))
        {
            var table = doc.MainDocumentPart!.Document!.Body!.Elements<Table>().First();
            var cell = table.Elements<TableRow>().First().Elements<TableCell>().First();
            cell.TableCellProperties ??= new TableCellProperties();
            cell.TableCellProperties.GridSpan = new GridSpan { Val = 64 };
        }
        var result = new DataExtractor().Extract(input with
        {
            CompetenceMatrix = new SourceFile(input.CompetenceMatrix.FileName, buffer.ToArray())
        });

        Assert.Contains(result.Issues, i => i.File == input.CompetenceMatrix.FileName &&
            i.Severity == IssueSeverity.Error && i.Message.Contains("Некорректное объединение ячеек"));
    }

    [Fact]
    public void Parallel_extractions_give_identical_results()
    {
        var extractor = new DataExtractor(); // один экземпляр на все потоки — состояния в нём нет
        var results = Enumerable.Range(0, 4).AsParallel().Select(_ => extractor.Extract(Fixtures.Input())).ToList();

        Assert.All(results, r =>
        {
            Assert.Equal(results[0].Disciplines.Count, r.Disciplines.Count);
            Assert.Equal(results[0].Matrix, r.Matrix);
            Assert.Equal(results[0].Issues, r.Issues);
        });
    }
}
