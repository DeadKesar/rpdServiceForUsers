using System.Text.RegularExpressions;
using RpdFos.Api.Tests.Documents;
using UglyToad.PdfPig;
using Xunit;

namespace RpdFos.Api.Tests.Integration;

public class FosPassportPdfTests(ConverterFixture app) : IClassFixture<ConverterFixture>
{
    [Fact]
    public async Task Passport_references_match_the_tests_in_the_converted_pdf()
    {
        var (docx, result) = FosPrintingTests.PrintSharedTests();
        using var document = docx;
        using var pdf = PdfDocument.Open(await app.Converter.ConvertAsync(result.Content));
        // Переносы внутри узкой ячейки паспорта зависят от метрик шрифта.
        var text = Regex.Replace(string.Concat(pdf.GetPages().Select(page => page.Text)), @"\s+", "");
        Assert.Contains("А:1.1–1.2,2.1", text);
        Assert.Contains("А(Безраздела):7", text);
        Assert.Contains("Б:1.3", text);
        Assert.Contains("Вопросы:1–2,4,6–7", text);
        Assert.Contains("1.1.Альфа", text);
        Assert.Contains("1.2.Бета", text);
        Assert.Contains("1.3.Гамма", text);
        Assert.Contains("2.1.Бета", text);
        Assert.Contains("7.Дельта", text);
    }
}
