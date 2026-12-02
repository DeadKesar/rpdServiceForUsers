using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using RpdFos.Api.Features.Assignments;
using RpdFos.Api.Features.Directory;
using RpdFos.Api.Infrastructure;
using RpdFos.Core.Data.Entities;
using RpdFos.Core.Directory;
using Xunit;

namespace RpdFos.Api.Tests.Integration;

/// <summary>
/// Перехват нарушений уникальных индексов (23505 → 409 ProblemDetails) и транзакционность замены сотрудника (этап 8.1, B1).
/// </summary>
[Collection(DatabaseCollection.Name)]
public class UniqueConstraintTests(DatabaseFixture app) : AssignmentTestBase(app)
{
    [Fact]
    public async Task Concurrent_assignment_returns_200_and_409_with_clear_message()
    {
        var (methodist, _) = await DocumentCircles.AccountAsync(App, AppRoles.Methodist);
        var (_, teacherRecord) = await DocumentCircles.AccountAsync(App, AppRoles.Teacher);
        var planId = await App.RealPlanIdAsync();
        Guid disciplineId = default;
        await App.WithDbAsync(async db =>
            disciplineId = (await db.Disciplines.FirstAsync(d => d.CurriculumPlanId == planId && d.Code == "Б1.О.04")).Id);

        await using var scope = App.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RpdFos.Core.Data.AppDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync();
        db.DisciplineAssignments.Add(new DisciplineAssignment
        {
            DisciplineId = disciplineId, EmployeeId = teacherRecord.Id,
            AssignedBy = teacherRecord.Id, AssignedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();

        // Второй запрос не видит незафиксированную вставку и ждёт блокировку уникального индекса до CommitAsync.
        var competing = methodist.PostAsJsonAsync("/api/discipline-assignments", new AssignRequest(teacherRecord.Id, [disciplineId]));
        await Task.Delay(250);
        await tx.CommitAsync();

        var response = await competing;
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = (await response.Content.ReadFromJsonAsync<ProblemDetails>())!;
        Assert.Equal("Сотрудник уже закреплён за этой дисциплиной", problem.Title);

        // Очистка тестового закрепления.
        await App.WithDbAsync(async clean =>
            await clean.DisciplineAssignments
                .Where(a => a.DisciplineId == disciplineId && a.EmployeeId == teacherRecord.Id)
                .ExecuteDeleteAsync());
    }

    [Fact]
    public async Task Replace_rolls_back_holder_vacate_and_returns_409_when_newcomer_email_conflicts()
    {
        var (admin, _) = await DocumentData.UserAsync(App, AppRoles.Admin);
        var takenEmail = $"taken-{Guid.NewGuid():N}@example.test";
        Guid departmentId = default;
        await App.WithDbAsync(async db => departmentId = (await db.Departments.FirstAsync()).Id);

        var other = await admin.PostAsJsonAsync("/api/admin/directory/records",
            new EmployeeRequest("Занятый З. З.", null, null, takenEmail, null, null, null, null, departmentId, null));
        Assert.Equal(HttpStatusCode.Created, other.StatusCode);

        var designation = $"Кафедра тест — {Guid.NewGuid():N}";
        var created = await admin.PostAsJsonAsync("/api/admin/directory/records",
            new EmployeeRequest("Держатель Д. Д.", null, null, null, "Должность", null, designation, null, departmentId, null));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var holder = (await created.Content.ReadFromJsonAsync<DirectoryEntry>())!;

        // Второе сохранение в ReplaceAsync падает на уникальном индексе email: транзакция откатывает снятие держателя.
        var response = await admin.PostAsJsonAsync($"/api/admin/directory/records/{holder.Id}/replace",
            new ReplaceRequest(null, new EmployeeRequest("Новый Н. Н.", null, null, takenEmail, null, null, null, null, null, null)));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = (await response.Content.ReadFromJsonAsync<ProblemDetails>())!;
        Assert.Equal("Email уже в справочнике", problem.Title);

        await App.WithDbAsync(async db =>
        {
            var kept = await db.Employees.AsNoTracking().SingleAsync(e => e.Id == holder.Id);
            Assert.True(kept.IsActive);
            Assert.Equal(designation, kept.OfficialDesignation);
            await db.Employees.Where(e => e.Id == holder.Id || e.Email == takenEmail).ExecuteDeleteAsync();
        });
    }

    [Theory]
    [InlineData("ix_document_templates_lineage_id_revision", "Новая редакция шаблона уже создана")]
    [InlineData("ix_document_templates_lineage_id", "Шаблон уже изменён в другой сессии")]
    [InlineData("ix_users_email", "Email уже в справочнике")]
    [InlineData("ix_departments_name", "Название занято")]
    [InlineData("ix_notification_preferences_user_id", "Настройки уведомлений уже изменены")]
    [InlineData("pk_email_change_requests", "Запрос на смену email уже выполняется")]
    [InlineData("UserNameIndex", "Email уже занят")]
    [InlineData("ix_discipline_assignments_discipline_id_employee_id", "Сотрудник уже закреплён за этой дисциплиной")]
    public async Task Unique_constraint_handler_maps_all_target_constraints_to_409(string constraintName, string expectedTitle)
    {
        await using var scope = App.Services.CreateAsyncScope();
        var handler = new UniqueConstraintExceptionHandler(scope.ServiceProvider.GetRequiredService<IProblemDetailsService>());
        var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        context.Request.Headers.Accept = "application/json";
        context.Response.Body = new MemoryStream();
        var pg = new PostgresException("duplicate key", "ERROR", "ERROR", PostgresErrorCodes.UniqueViolation,
            constraintName: constraintName);
        var handled = await handler.TryHandleAsync(context, new DbUpdateException("unique", pg), CancellationToken.None);

        Assert.True(handled);
        Assert.Equal(StatusCodes.Status409Conflict, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        var problem = (await System.Text.Json.JsonSerializer.DeserializeAsync<ProblemDetails>(context.Response.Body))!;
        Assert.Equal(expectedTitle, problem.Title);
    }
}
