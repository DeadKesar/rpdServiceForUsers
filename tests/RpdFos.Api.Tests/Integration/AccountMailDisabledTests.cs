using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using RpdFos.Api.Features.Profile;
using RpdFos.Core.Data.Entities;
using Xunit;

namespace RpdFos.Api.Tests.Integration;

[Collection(DatabaseCollection.Name)]
public partial class AccountMailDisabledTests(DatabaseFixture app)
{
    private FakeMailSender Mail => app.Services.GetRequiredService<FakeMailSender>();

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex AntiforgeryField();

    [Fact]
    public async Task Forgot_password_gives_the_same_answer_without_sending_mail()
    {
        var (_, _, email, _) = await AccountData.CreateAsync(app, [AppRoles.Teacher]);
        var connections = Mail.Connections;
        using var browser = app.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost")
        });
        const string page = "/Account/ForgotPassword";
        const string message = "Восстановление пароля по почте не настроено. Обратитесь к администратору.";
        var get = await browser.GetStringAsync(page);
        Assert.Contains(message, WebUtility.HtmlDecode(get));
        Assert.DoesNotContain("Отправить ссылку", WebUtility.HtmlDecode(get));
        var form = await browser.GetStringAsync("/Account/Login");
        var token = AntiforgeryField().Match(form).Groups[1].Value;
        Assert.NotEmpty(token);

        async Task<string> SubmitAsync(string address)
        {
            using var body = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["Email"] = address,
                ["__RequestVerificationToken"] = token
            });
            using var response = await browser.PostAsync(page, body);
            response.EnsureSuccessStatusCode();
            return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        }

        var known = await SubmitAsync(email);
        Assert.Contains(message, known);
        Assert.Equal(known, await SubmitAsync($"unknown-{Guid.NewGuid():N}@test.local"));
        Assert.Equal(connections, Mail.Connections);
    }

    [Fact]
    public async Task Invitation_and_email_change_are_unavailable_without_mail()
    {
        var (profile, _, email, id) = await AccountData.CreateAsync(app, [AppRoles.Teacher]);
        using var admin = app.CreateClientFor(AppRoles.Admin);
        var connections = Mail.Connections;
        Assert.False(await admin.GetFromJsonAsync<bool>("/api/admin/users/mail-enabled"));

        var invite = await admin.PostAsync($"/api/admin/users/{id}/invitation", null);
        Assert.Equal(HttpStatusCode.Conflict, invite.StatusCode);
        Assert.Equal("Почта выключена — задайте временный пароль.",
            (await invite.Content.ReadFromJsonAsync<ProblemDetails>())!.Detail);

        var change = await profile.PostAsJsonAsync("/api/profile/email-change", new EmailChangeRequestBody("new@test.local"));
        Assert.Equal(HttpStatusCode.Conflict, change.StatusCode);
        Assert.Equal("Почта выключена. Обратитесь к администратору.",
            (await change.Content.ReadFromJsonAsync<ProblemDetails>())!.Detail);

        var data = (await profile.GetFromJsonAsync<ProfileItem>("/api/profile"))!;
        Assert.False(data.MailEnabled);
        Assert.Null(data.EmailChange);
        Assert.Equal(email, data.Email);
        Assert.Equal(connections, Mail.Connections);
    }
}
