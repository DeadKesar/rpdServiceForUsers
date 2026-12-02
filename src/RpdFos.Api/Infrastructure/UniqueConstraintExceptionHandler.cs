using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using RpdFos.Core.Data;
using RpdFos.Core.Data.Entities;
using RpdFos.Core.Directory;

namespace RpdFos.Api.Infrastructure;

/// <summary>
/// Сквозной механизм: гонка при вставке/обновлении по уникальному индексу PostgreSQL (код <c>23505</c>)
/// превращается в ответ <c>409 Conflict</c> в формате ProblemDetails с понятным текстом (этап 8.1, B1).
/// </summary>
public sealed class UniqueConstraintExceptionHandler(IProblemDetailsService problemDetails) : IExceptionHandler
{
    private static readonly Dictionary<string, (string Title, string Detail)> ByConstraint =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["ix_discipline_assignments_discipline_id_employee_id"] =
                ("Сотрудник уже закреплён за этой дисциплиной", "Обновите страницу и повторите действие."),
            ["ix_document_templates_lineage_id_revision"] =
                ("Новая редакция шаблона уже создана", "Обновите страницу и откройте созданную редакцию."),
            ["ix_document_templates_lineage_id"] =
                ("Шаблон уже изменён в другой сессии", "Опубликованная редакция изменилась. Обновите страницу и повторите действие."),
            ["ux_document_templates_lineage_published"] =
                ("Шаблон уже изменён в другой сессии", "Опубликованная редакция изменилась. Обновите страницу и повторите действие."),
            ["ix_users_email"] =
                ("Email уже в справочнике", "Этот email уже указан у другой записи справочника сотрудников."),
            ["ix_users_identity_subject"] =
                ("Запись справочника уже связана", "У этого сотрудника уже есть учётная запись."),
            ["ix_users_official_designation"] =
                ("Официальное название занято", "Другая действующая запись уже занимает это официальное название."),
            ["ix_users_signatory_role_department_id"] =
                ("Место подписанта уже занято", "На этой кафедре уже есть действующий заведующий."),
            ["ux_users_department_signatory"] =
                ("Место подписанта уже занято", "На этой кафедре уже есть действующий заведующий."),
            ["ix_users_signatory_role_institute_id"] =
                ("Место подписанта уже занято", "В этом институте уже есть действующий директор."),
            ["ux_users_institute_signatory"] =
                ("Место подписанта уже занято", "В этом институте уже есть действующий директор."),
            ["ix_employee_umk_chair_directions_direction_id"] =
                ("Место подписанта уже занято", "На этом направлении уже есть действующий председатель УМК."),
            ["ix_departments_name"] =
                ("Название занято", "Другая кафедра уже называется так."),
            ["ix_departments_short_name"] =
                ("Краткое название занято", "У другой кафедры такое же краткое название."),
            ["ix_departments_code"] =
                ("Код кафедры занят", "Другая кафедра уже имеет такой код."),
            ["ix_notification_preferences_user_id"] =
                ("Настройки уведомлений уже изменены", "Настройки были сохранены в другом запросе. Обновите страницу и повторите действие."),
            ["pk_email_change_requests"] =
                ("Запрос на смену email уже выполняется", "Повторите действие через несколько секунд."),
            ["UserNameIndex"] =
                ("Email уже занят", "Учётная запись с таким email уже существует."),
            ["EmailIndex"] =
                ("Email уже занят", "Учётная запись с таким email уже существует.")
        };

    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is not DbUpdateException dbEx ||
            dbEx.GetBaseException() is not PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } pg)
            return false;

        var (title, detail) = pg.ConstraintName is not null && ByConstraint.TryGetValue(pg.ConstraintName, out var known)
            ? known
            : ("Конфликт данных", "Запись с такими данными уже существует. Обновите страницу и повторите действие.");
        if (pg.ConstraintName == "ix_employee_umk_chair_directions_direction_id" &&
            dbEx.Entries.Select(e => e.Entity).OfType<EmployeeUmkChairDirection>().FirstOrDefault() is { } link)
        {
            var db = httpContext.RequestServices.GetRequiredService<AppDbContext>();
            if (await EmployeeDirectory.UmkChairConflictAsync(db, link.EmployeeId, [link.DirectionId], cancellationToken) is { } conflict)
                detail = conflict.Detail;
        }

        httpContext.Response.StatusCode = StatusCodes.Status409Conflict;
        await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = title,
                Detail = detail
            }
        });
        return true;
    }
}
