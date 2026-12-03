using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using RpdFos.Api.Features.Imports;
using RpdFos.Core.Data.Entities;
using RpdFos.Core.Documents;
using RpdFos.Core.Import;
using Xunit;

namespace RpdFos.Api.Tests.Integration;

/// <summary>API импорта: загрузка файлов, фоновый разбор в очереди parsing, статус и замечания.</summary>
[Collection(DatabaseCollection.Name)]
public class ImportsApiTests(DatabaseFixture app)
{
    // Комплект «Импорта данных» — три файла: должности с этапа 5.2 загружает администратор в «Справочнике сотрудников».
    private static readonly string[] Fields = ["plan", "competences", "matrix"];

    [Fact]
    public async Task Methodist_uploads_real_files_and_import_runs_in_background()
    {
        var (client, actor) = await DocumentData.UserAsync(app, AppRoles.Methodist);

        var files = ImportFiles.Read();
        files[0] = ($"C:\\fakepath\\{files[0].Name}", files[0].Content);
        var response = await client.PostAsync("/api/imports", Form(files));

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var accepted = (await response.Content.ReadFromJsonAsync<ImportAccepted>())!;
        Assert.Equal($"/api/imports/{accepted.Id}", response.Headers.Location?.OriginalString);
        await AssertAuditAsync(app, accepted.Id, actor.Id, ImportFiles.All.Take(3).Select(f => f.Name).ToArray());

        var run = await WaitForCompletionAsync(client, accepted.Id);
        Assert.Equal(ParserRunStatuses.Partial, run.Status);
        Assert.Equal(new ImportCounts(46, 17, 0), run.Counts);
        Assert.Null(run.Files.Positions);
        Assert.Equal("plan-09.04.04-2023.xlsx", run.Files.Plan);
        Assert.NotNull(run.CurriculumPlanId);
        // Ошибка разбора — с файлом, таблицей и строкой.
        Assert.Contains(run.Issues, i => i is { Severity: ImportIssue.Error, File: "matrix-09.04.04.docx", Sheet: "Таблица 3", Row: 39 });

        var list = await client.GetFromJsonAsync<List<ImportRunItem>>("/api/imports");
        var item = Assert.Single(list!, r => r.Id == accepted.Id);
        Assert.Equal((1, run.Issues.Count - 1), (item.Errors, item.Warnings));
    }

    [Fact]
    public async Task Teacher_cannot_upload()
    {
        var response = await app.CreateClientFor(AppRoles.Teacher).PostAsync("/api/imports", Form(ImportFiles.Read()));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Account_without_directory_record_cannot_upload()
    {
        // Методист по роли, но его учётная запись не связана со справочником сотрудников.
        var response = await app.CreateClientFor(AppRoles.Methodist, Guid.NewGuid().ToString())
            .PostAsync("/api/imports", Form(ImportFiles.Read()));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Wrong_extension_is_422()
    {
        var files = ImportFiles.Read();
        files[0] = ("plan.docx", files[0].Content);

        var response = await (await MethodistClientAsync()).PostAsync("/api/imports", Form(files));

        await AssertRejectedAsync(response, "plan");
    }

    [Fact]
    public async Task Same_file_in_two_fields_is_422()
    {
        var files = ImportFiles.Read();
        files[2] = ("matrix-09.04.04.docx", files[1].Content); // список компетенций вместо матрицы

        var response = await (await MethodistClientAsync()).PostAsync("/api/imports", Form(files));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<Microsoft.AspNetCore.Mvc.ValidationProblemDetails>();
        Assert.Equal("Один и тот же файл загружен в поля «Список компетенций», «Матрица компетенций».",
            Assert.Single(problem!.Errors["matrix"]));
    }

    [Fact]
    public async Task Missing_required_file_is_422()
    {
        var response = await (await MethodistClientAsync()).PostAsync("/api/imports", Form(ImportFiles.Read().Take(2).ToList()));

        await AssertRejectedAsync(response, "matrix");
    }

    [Fact]
    public async Task Invalid_multipart_is_422()
    {
        using var content = new StringContent("обрыв");
        content.Headers.ContentType = new MediaTypeHeaderValue("multipart/form-data");
        var response = await (await MethodistClientAsync()).PostAsync("/api/imports", content);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task Request_over_35_mib_is_413()
    {
        using var content = new ByteArrayContent([]);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse("multipart/form-data; boundary=sample");
        content.Headers.ContentLength = 35L * 1024 * 1024 + 1;
        var response = await (await MethodistClientAsync()).PostAsync("/api/imports", content);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task Office_extension_without_zip_signature_is_422()
    {
        var files = ImportFiles.Read();
        files[0] = ("plan.xlsx", "Текст"u8.ToArray());
        await AssertRejectedAsync(await (await MethodistClientAsync()).PostAsync("/api/imports", Form(files)), "plan");
    }

    [Fact]
    public async Task Invalid_fgos_date_is_422_before_enqueueing_import()
    {
        var files = ImportFiles.Read();
        using var workbook = new XLWorkbook();
        var title = workbook.AddWorksheet("Титул");
        title.Cell("A4").Value = "Образовательный стандарт";
        title.Cell("B4").Value = "Приказ № 123 от 31.02.2026";
        using var buffer = new MemoryStream();
        workbook.SaveAs(buffer);
        files[0] = ("plan.xlsx", buffer.ToArray());

        var response = await (await MethodistClientAsync()).PostAsync("/api/imports", Form(files));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<Microsoft.AspNetCore.Mvc.ValidationProblemDetails>();
        Assert.Contains("лист «Титул», строка 4", Assert.Single(problem!.Errors["plan"]));
        Assert.Null(response.Headers.Location);
    }

    // ---------- Помощники ----------

    internal static async Task AssertAuditAsync(DatabaseFixture app, Guid run, Guid actor, string[] files)
    {
        var admin = app.CreateClientFor(AppRoles.Admin);
        var page = await admin.GetFromJsonAsync<AuditPage>($"/api/audit?eventType={AuditEvents.ImportStarted}&userId={actor}");
        var row = Assert.Single(page!.Items);
        Assert.Equal(actor, row.UserId);
        Assert.Equal(AuditEvents.ImportStarted, row.EventType);
        await app.WithDbAsync(async db =>
        {
            var entry = await db.AuditLog.SingleAsync(a => a.Id == row.Id);
            var expected = System.Text.Json.JsonSerializer.SerializeToNode(new { run, files });
            Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(entry.Payload)));
        });
    }

    private async Task<HttpClient> MethodistClientAsync()
    {
        Employee? methodist = null;
        await app.WithDbAsync(async db => methodist = await ImportFiles.AddMethodistAsync(db));
        return app.CreateClientFor(AppRoles.Methodist, methodist!.IdentitySubject);
    }

    private static MultipartFormDataContent Form(IReadOnlyList<(string Name, byte[] Content)> files)
    {
        var form = new MultipartFormDataContent();
        for (var i = 0; i < files.Count && i < Fields.Length; i++)
        {
            var content = new ByteArrayContent(files[i].Content);
            content.Headers.ContentType = new MediaTypeHeaderValue(ImportFiles.All[i].Mime);
            form.Add(content, Fields[i], files[i].Name);
        }
        return form;
    }

    private static async Task AssertRejectedAsync(HttpResponseMessage response, string field)
    {
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<Microsoft.AspNetCore.Mvc.ValidationProblemDetails>();
        Assert.Contains(field, problem!.Errors.Keys);
    }

    private static async Task<ImportRunDetails> WaitForCompletionAsync(HttpClient client, Guid id)
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            var run = (await client.GetFromJsonAsync<ImportRunDetails>($"/api/imports/{id}"))!;
            if (run.Status != ParserRunStatuses.Running || DateTime.UtcNow > deadline) return run;
            await Task.Delay(500);
        }
    }
}
