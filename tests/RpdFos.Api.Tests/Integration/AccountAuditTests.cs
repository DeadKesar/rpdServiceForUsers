using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using RpdFos.Api.Features.Users;
using RpdFos.Core.Data.Entities;
using RpdFos.Core.Documents;
using Xunit;

namespace RpdFos.Api.Tests.Integration;

[Collection(AccountMailCollection.Name)]
public class AccountAuditTests(AccountMailDatabaseFixture app)
{
    [Fact]
    public async Task Successful_account_operations_are_filterable_by_actor_and_type_with_only_expected_payload()
    {
        var (admin, actor, _, _) = await AccountData.CreateAsync(app, [AppRoles.Admin]);
        var created = await admin.PostAsJsonAsync("/api/admin/users", new CreateUserRequest(
            $"audit-{Guid.NewGuid():N}@test.local", "Сотрудник Обезличенный", null, [AppRoles.Teacher]));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<UserItem>())!.Id;
        var url = $"/api/admin/users/{id}";
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"{url}/roles", new RolesRequest([AppRoles.Methodist]))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync($"{url}/password", new PasswordRequest("Test-New-Passw0rd"))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"{url}/invitation", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"{url}/deactivate", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync($"{url}/invitation", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"{url}/activate", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"{url}/activate", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"{url}/roles", new RolesRequest([AppRoles.Methodist]))).StatusCode);

        var expected = new Dictionary<string, string>
        {
            [AuditEvents.AccountCreated] = """{"roles":["teacher"]}""",
            [AuditEvents.RolesChanged] = """{"before":["teacher"],"after":["methodist"]}""",
            [AuditEvents.TemporaryPasswordSet] = "{}",
            [AuditEvents.InvitationSent] = "{}",
            [AuditEvents.AccountDisabled] = "{}",
            [AuditEvents.AccountEnabled] = "{}"
        };
        foreach (var (eventType, payload) in expected)
        {
            var filtered = await admin.GetFromJsonAsync<AuditPage>($"/api/audit?userId={actor.Id}&eventType={eventType}");
            var row = Assert.Single(filtered!.Items);
            Assert.Equal(eventType, row.EventType);
            Assert.Equal(actor.Id, row.UserId);
            Assert.Equal(AuditEntities.User, row.EntityType);
            Assert.Equal(id, row.EntityId);
            await app.WithDbAsync(async db =>
            {
                var actual = await db.AuditLog.Where(e => e.Id == row.Id).Select(e => e.Payload).SingleAsync();
                Assert.True(JsonNode.DeepEquals(JsonNode.Parse(payload), JsonNode.Parse(actual)));
            });
        }
    }
}
