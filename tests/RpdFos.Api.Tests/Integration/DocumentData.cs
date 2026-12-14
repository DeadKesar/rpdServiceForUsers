using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using RpdFos.Api.Features.Documents;
using RpdFos.Api.Features.Users;
using RpdFos.Core.Data.Entities;
using Xunit;

namespace RpdFos.Api.Tests.Integration;

/// <summary>Сценарии документов на реальном плане 09.04.04: авторы, опубликованные шаблоны, дисциплины, создание.</summary>
public static class DocumentData
{
    /// <summary>Пользователь с ролью и своей записью справочника.</summary>
    public static async Task<(HttpClient Client, Employee Employee)> UserAsync(DatabaseFixture app, string role = AppRoles.Teacher)
    {
        Employee? employee = null;
        await app.WithDbAsync(async db => employee = await ImportFiles.AddMethodistAsync(db));
        return (app.CreateClientFor(role, employee!.IdentitySubject), employee);
    }

    /// <summary>Электронные места, при которых подписант не находится: председателя УМК в файле должностей нет.</summary>
    public static readonly string[] SeatsWithMissingSignatory =
        [SignatoryRoles.DepartmentHead, SignatoryRoles.UmuHead, SignatoryRoles.UmkChair];

    /// <param name="electronicSeats">Электронные места листа согласования вместо стандартных (заведующий кафедрой и начальник УМУ).</param>
    public static async Task<DocumentTemplate> PublishedTemplateAsync(DatabaseFixture app, IReadOnlyCollection<string>? electronicSeats = null)
    {
        var planId = await app.RealPlanIdAsync();
        DocumentTemplate? template = null;
        await app.WithDbAsync(async db => template = await TemplateData.AddPublishedAsync(db, planId, electronicSeats: electronicSeats));
        return template!;
    }

    /// <summary>
    /// Учётная запись согласующего, связанная с записью справочника, которую правило листа согласования находит
    /// для дисциплины (<paramref name="role"/> — категория подписанта места).
    /// </summary>
    /// <param name="accountRoles">Роли учётной записи: заведующий кафедрой обычно и преподаватель, и согласующий.</param>
    public static async Task<(HttpClient Client, Employee Employee)> SignatoryAsync(
        DatabaseFixture app, Guid disciplineId, string role, string accountRoles = AppRoles.Approver)
    {
        Employee? employee = null;
        await app.WithDbAsync(async db =>
        {
            var departmentId = await db.Disciplines.Where(d => d.Id == disciplineId).Select(d => d.DepartmentId).SingleAsync();
            employee = await db.Employees.Where(e => e.IsActive && e.SignatoryRole == role &&
                    (role != SignatoryRoles.DepartmentHead || e.DepartmentId == departmentId))
                .OrderBy(e => e.ShortName).FirstAsync();
        });
        // Запись из файла должностей — без входа: учётную запись с ролью «Утверждающий» создаёт и связывает с ней
        // администратор, как на странице «Пользователи».
        if (employee!.IdentitySubject is null)
        {
            var created = await app.CreateClientFor(AppRoles.Admin).PostAsJsonAsync("/api/admin/users", new CreateUserRequest(
                $"approver-{Guid.NewGuid():N}@test.local", "Согласующий Сотрудник Обезличенный", "Test-Passw0rd", [AppRoles.Approver], employee.Id));
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            await app.WithDbAsync(async db => employee = await db.Employees.SingleAsync(e => e.Id == employee.Id));
        }
        return (app.CreateClientFor(accountRoles, employee!.IdentitySubject), employee);
    }

    public static async Task<Guid> DisciplineAsync(DatabaseFixture app, string code)
    {
        var planId = await app.RealPlanIdAsync();
        var id = Guid.Empty;
        await app.WithDbAsync(async db =>
            id = await db.Disciplines.Where(d => d.CurriculumPlanId == planId && d.Code == code).Select(d => d.Id).SingleAsync());
        return id;
    }

    public static async Task<DocumentDetails> CreateAsync(DatabaseFixture app, HttpClient client, Guid templateId, string code)
    {
        var response = await client.PostAsJsonAsync("/api/documents",
            new CreateDocumentRequest(templateId, await DisciplineAsync(app, code)));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<DocumentDetails>())!;
    }

    public static async Task<SectionSaved> PatchAsync(HttpClient client, Guid documentId, string section, int version, JsonNode? value)
    {
        var response = await client.PatchAsJsonAsync($"/api/documents/{documentId}/sections/{section}",
            new SectionUpdateRequest(version, JsonDocument.Parse(value?.ToJsonString() ?? "null").RootElement));
        Assert.True(response.IsSuccessStatusCode, $"{section}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<SectionSaved>())!;
    }

    /// <summary>
    /// Заполняет созданную РПД так, чтобы она прошла полную проверку: цели и задачи, по индикатору у каждой
    /// компетенции матрицы, самоподготовка на все часы самостоятельной работы, тема с часами плана, по записи
    /// в видимых условных разделах, основная литература. Возвращает текущую версию документа.
    /// </summary>
    public static async Task<int> FillForSubmissionAsync(HttpClient client, DocumentDetails created)
    {
        var id = created.Document.Id;
        var version = created.Document.Version;
        var plan = Sums(created.Payload);
        var visible = created.Metadata.Sections.Where(s => s.Visible).Select(s => s.Key).ToHashSet();
        var semesters = created.Payload.GetProperty("hours_distribution").GetProperty("semesters").EnumerateArray().ToArray();

        var sections = new Dictionary<string, JsonNode>
        {
            ["hours_distribution"] = WithSelfStudy(created.Payload, new JsonObject { ["kind"] = "самоподготовка" }),
            ["goals_and_objectives"] = new JsonObject
            {
                ["goals"] = "<p>Сформировать у обучающихся умения строить и исследовать математические модели систем.</p>",
                ["objectives"] = new JsonArray("Освоить методы построения моделей систем")
            },
            ["competences"] = new JsonArray(created.Metadata.CompetenceCandidates.Where(c => c.Indicators.Count > 0)
                .Select(c => (JsonNode)new JsonObject
                {
                    ["code"] = c.Code, ["formulation"] = c.Formulation,
                    ["indicators"] = new JsonArray(new JsonObject { ["code"] = c.Indicators[0].Code, ["text"] = c.Indicators[0].Text })
                }).ToArray()),
            // По теме на семестр трудоёмкости — с его часами (у тем есть семестр, этап 5.2).
            ["thematic_plan"] = new JsonArray(semesters
                .Select((s, i) => (JsonNode)new JsonObject
                {
                    ["section_number"] = i + 1, ["section_title"] = $"Раздел {i + 1}. Основы моделирования", ["semester"] = s.GetProperty("semester").GetInt32(),
                    ["topic_title"] = $"Основы моделирования систем, часть {i + 1}",
                    ["hours"] = new JsonObject
                    {
                        ["lectures"] = Int(s, "lectures"), ["lab_hours"] = Int(s, "lab_hours"),
                        ["self_study"] = Int(s, "self_study")
                    }
                }).ToArray()),
            ["literature"] = new JsonObject
            {
                ["main"] = new JsonArray(new JsonObject
                {
                    ["citation"] = "Петров П. П. Моделирование систем : учебник. — Москва : Наука, 2024. — 320 с.",
                    ["year"] = DateTime.Today.Year - 1
                }),
                ["additional"] = new JsonArray()
            }
        };
        if (visible.Contains("practical_classes"))
            sections["practical_classes"] = new JsonArray(semesters.Select((s, i) => (Semester: s, Section: i + 1))
                .Where(x => Int(x.Semester, "practice") > 0)
                .Select((x, i) => (JsonNode)new JsonObject
                {
                    ["number"] = $"{i + 1}", ["section_number"] = x.Section, ["title"] = "Построение модели",
                    ["hours"] = Int(x.Semester, "practice")
                }).ToArray());
        if (visible.Contains("lab_works"))
            sections["lab_works"] = new JsonArray(new JsonObject { ["number"] = "1", ["title"] = "Исследование модели", ["hours"] = plan.Labs });
        if (visible.Contains("course_work"))
            sections["course_work"] = new JsonObject { ["kind"] = "course_project", ["topics"] = new JsonArray("Модель системы массового обслуживания") };

        // Должности составителя в справочнике тестов нет — автор вводит её сам.
        var approval = JsonNode.Parse(created.Payload.GetProperty("approval_sheet").GetRawText())!;
        foreach (var developer in approval["developers"]!.AsArray().OfType<JsonObject>())
            developer["position"] ??= "доцент";
        sections["approval_sheet"] = approval;

        foreach (var (section, value) in sections)
            version = (await PatchAsync(client, id, section, version, value)).Version;
        return version;
    }

    /// <summary>
    /// Трудоёмкость документа с видами самостоятельной работы: последний вид получает остаток часов самостоятельной
    /// работы каждого семестра, остальные — свои часы как есть.
    /// </summary>
    public static JsonObject WithSelfStudy(JsonElement payload, params JsonObject[] kinds)
    {
        var hours = JsonNode.Parse(payload.GetProperty("hours_distribution").GetRawText())!.AsObject();
        var last = kinds[^1];
        var rest = new JsonArray();
        foreach (var semester in hours["semesters"]!.AsArray())
        {
            var number = (int)semester!["semester"]!;
            var taken = kinds[..^1].SelectMany(k => k["hours"]?.AsArray() ?? [])
                .Where(h => (int)h!["semester"]! == number).Sum(h => (int)h!["hours"]!);
            var left = ((int?)semester["self_study"] ?? 0) - taken;
            if (left > 0) rest.Add(new JsonObject { ["semester"] = number, ["hours"] = left });
        }
        last["hours"] = rest;
        hours["self_study_kinds"] = new JsonArray(kinds.Select(k => (JsonNode)k).ToArray());
        return hours;
    }

    /// <summary>Часы плана по видам занятий — сумма по семестрам трудоёмкости документа.</summary>
    public static (int Lectures, int Practice, int Labs, int SelfStudy) Sums(JsonElement payload)
    {
        var semesters = payload.GetProperty("hours_distribution").GetProperty("semesters").EnumerateArray().ToList();
        int Sum(string key) => semesters.Sum(s => s.TryGetProperty(key, out var v) ? v.GetInt32() : 0);
        return (Sum("lectures"), Sum("practice"), Sum("lab_hours"), Sum("self_study"));
    }

    private static int Int(JsonElement node, string key) => node.TryGetProperty(key, out var v) ? v.GetInt32() : 0;
}
