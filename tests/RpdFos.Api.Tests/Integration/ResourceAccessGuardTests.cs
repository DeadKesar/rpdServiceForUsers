using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using RpdFos.Api.Features.Documents;
using RpdFos.Api.Tests.Documents;
using RpdFos.Core.Data.Entities;
using Xunit;

namespace RpdFos.Api.Tests.Integration;

/// <summary>
/// Охранный тест доступа по идентификатору ресурса (этап 8.1, A2; FR-DOC-08): чужие документ, файл, рисунок,
/// замечание, уведомление, задача печати и история не отдаются ни по прямому адресу, ни подстановкой в свой документ.
/// </summary>
[Collection(DatabaseCollection.Name)]
public class ResourceAccessGuardTests(DatabaseFixture app)
{
    [Fact]
    public async Task Foreign_resource_identifiers_are_not_served_to_another_teacher()
    {
        var (author, authorEmp) = await DocumentData.UserAsync(app);
        var (stranger, _) = await DocumentData.UserAsync(app);
        var (methodist, _) = await DocumentData.UserAsync(app, AppRoles.Methodist);
        var templateId = (await DocumentData.PublishedTemplateAsync(app)).Id;

        var authorDoc = await DocumentData.CreateAsync(app, author, templateId, "Б1.О.10");
        var strangerDoc = await DocumentData.CreateAsync(app, stranger, templateId, "Б1.О.11");
        var authorDocId = authorDoc.Document.Id;
        var strangerDocId = strangerDoc.Document.Id;

        var image = await DocumentImagesApiTests.UploadedAsync(author, authorDocId, TestImages.Png(seed: 77));
        var version = await DocumentData.FillForSubmissionAsync(author, authorDoc);
        var submitted = await author.PostAsJsonAsync($"/api/documents/{authorDocId}/submit", new DocumentVersionRequest(version));
        Assert.Equal(HttpStatusCode.OK, submitted.StatusCode);
        version = (await submitted.Content.ReadFromJsonAsync<DocumentItem>())!.Version;

        var commentResp = await methodist.PostAsJsonAsync($"/api/documents/{authorDocId}/comments",
            new CommentRequest("/goals_and_objectives/goals", "Замечание для проверки доступа"));
        Assert.Equal(HttpStatusCode.Created, commentResp.StatusCode);
        var commentId = (await commentResp.Content.ReadFromJsonAsync<CommentItem>())!.Id;

        var returned = await methodist.PostAsJsonAsync($"/api/documents/{authorDocId}/return", new ReturnRequest(version, null));
        Assert.Equal(HttpStatusCode.OK, returned.StatusCode);

        var generation = await DocxGenerationTests.PrintAsync(author, authorDoc);
        Assert.NotNull(generation.FileId);

        Guid notificationId = Guid.Empty;
        await app.WithDbAsync(async db =>
        {
            notificationId = await db.Notifications
                .Where(n => n.RecipientId == authorEmp.Id)
                .Select(n => n.Id)
                .FirstAsync();
        });

        // Прямые обращения по идентификатору чужого документа и его ресурсов.
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.GetAsync($"/api/documents/{authorDocId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.GetAsync($"/api/documents/{authorDocId}/comments")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.PostAsync($"/api/documents/{authorDocId}/comments/{commentId}/resolve", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.GetAsync($"/api/documents/{authorDocId}/generations")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.GetAsync($"/api/documents/{authorDocId}/generations/{generation.TaskId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.GetAsync($"/api/documents/{authorDocId}/files/{generation.FileId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.GetAsync(image.Url)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.GetAsync($"/api/documents/{authorDocId}/history")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.PostAsync($"/api/notifications/{notificationId}/read", null)).StatusCode);

        // Подстановка чужих идентификаторов задачи печати, файла и замечания в маршрут своего документа.
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"/api/documents/{strangerDocId}/generations/{generation.TaskId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"/api/documents/{strangerDocId}/files/{generation.FileId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.PostAsync($"/api/documents/{strangerDocId}/comments/{commentId}/resolve", null)).StatusCode);
    }
}
