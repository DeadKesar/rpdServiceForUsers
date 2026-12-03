using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RpdFos.Core.Data;
using RpdFos.Core.Data.Entities;

namespace RpdFos.Core.Directory;

/// <summary>Поля записи справочника; направления указываются у председателя УМК.</summary>
public sealed record EmployeeData(
    string ShortName, string? NameForDocument, string? FullName, string? Email, string? Position, string? AcademicDegree,
    string? OfficialDesignation, string? SignatoryRole, Guid? DepartmentId, Guid? InstituteId, Guid[]? DirectionIds = null);

public enum DirectoryProblemKind { NotFound, Invalid, Conflict, Forbidden }

/// <summary>Отказ: что не так (422 — неверные данные, 409 — конфликт с другой записью) и понятный текст.</summary>
public sealed record DirectoryProblem(DirectoryProblemKind Kind, string Title, string Detail);

/// <summary>
/// Справочник сотрудников на странице администратора (этап 5.2, S-51): правила — общие с загрузкой файла
/// должностей. Официальное название уникально среди активных записей; место подписанта — одно на кафедру, на
/// институт и на направление подготовки (председатель УМК); категория согласована с оргструктурой
/// (<c>ck_users_signatory_scope</c>); смена человека на должности освобождает
/// прежнюю запись (<see cref="Vacate"/>). Каждое изменение — запись в журнале аудита: кто, когда, было, стало.
/// Сохраняет вызывающий.
/// </summary>
public sealed class EmployeeDirectory(AppDbContext db, TimeProvider clock)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private IQueryable<Employee> EmployeesWithDirections => db.Employees.Include(e => e.UmkChairDirections);

    /// <summary>
    /// Место подписанта в подразделении: заведующий (и исполняющий обязанности) — одно на кафедру,
    /// директор — одно на институт.
    /// </summary>
    public static string? SeatOf(string? role, Guid? departmentId, Guid? instituteId) => role switch
    {
        SignatoryRoles.DepartmentHead or SignatoryRoles.DepartmentHeadActing when departmentId is not null => $"{role}:{departmentId}",
        SignatoryRoles.InstituteDirector => $"{role}:{instituteId}",
        _ => null
    };

    /// <summary>
    /// Прежний сотрудник на должности: место (официальное название, категория подписанта и направление председателя
    /// УМК) снимается, а не переписывается человек — на запись ссылаются прошлые согласования. Справочная запись без
    /// учётной записи больше не нужна — неактивна; с учётной записью остаётся активной: бывший заведующий, оставшийся
    /// преподавателем, не теряет доступ.
    /// </summary>
    public static void Vacate(Employee previous, DateTimeOffset now)
    {
        previous.OfficialDesignation = null;
        previous.SignatoryRole = null;
        previous.UmkChairDirections.Clear();
        if (previous.IdentitySubject is null) previous.IsActive = false;
        previous.UpdatedAt = now;
    }

    public async Task<(Employee? Employee, DirectoryProblem? Problem)> CreateAsync(EmployeeData data, Guid by, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var employee = new Employee { CanLogin = false, CreatedAt = now };
        if (await ApplyAsync(employee, data, ct) is { } problem) return (null, problem);
        employee.UpdatedAt = now;
        db.Employees.Add(employee);
        Audit(AuditEvents.EmployeeCreated, employee.Id, by, null, Snapshot(employee));
        return (employee, null);
    }

    public async Task<(Employee? Employee, DirectoryProblem? Problem)> UpdateAsync(Guid id, EmployeeData data, Guid by, CancellationToken ct)
    {
        var employee = await EmployeesWithDirections.SingleOrDefaultAsync(e => e.Id == id, ct);
        if (employee is null) return (null, NotFound());
        var before = Snapshot(employee);
        if (await ApplyAsync(employee, data, ct) is { } problem) return (null, problem);
        employee.UpdatedAt = clock.GetUtcNow();
        db.Entry(employee).Property(e => e.UpdatedAt).IsModified = true;
        Audit(AuditEvents.EmployeeUpdated, employee.Id, by, before, Snapshot(employee));
        return (employee, null);
    }

    /// <summary>Деактивировать (<paramref name="active"/> = false) или вернуть запись: возвращённая — по тем же правилам места.</summary>
    public async Task<(Employee? Employee, DirectoryProblem? Problem)> SetActiveAsync(
        Guid id, bool active, Guid by, bool canManageAccounts, CancellationToken ct)
    {
        var employee = await EmployeesWithDirections.SingleOrDefaultAsync(e => e.Id == id, ct);
        if (employee is null) return (null, NotFound());
        // Неактивная запись не определяется по токену при работе в системе.
        if (employee.IdentitySubject is not null && !canManageAccounts)
            return (null, new(DirectoryProblemKind.Forbidden, "Запись связана с учётной записью",
                "Изменить активность такой записи может администратор."));
        if (employee.IsActive == active) return (employee, null);
        var before = Snapshot(employee);
        if (active && await ConflictAsync(employee.Id, employee.OfficialDesignation, employee.SignatoryRole, employee.DepartmentId,
                employee.InstituteId, DirectionIds(employee), ct) is { } conflict)
            return (null, conflict);
        employee.IsActive = active;
        foreach (var direction in employee.UmkChairDirections)
            direction.IsActive = active;
        employee.UpdatedAt = clock.GetUtcNow();
        Audit(active ? AuditEvents.EmployeeReactivated : AuditEvents.EmployeeDeactivated, employee.Id, by, before, Snapshot(employee));
        return (employee, null);
    }

    /// <summary>
    /// «Сменить сотрудника на должности»: место (официальное название, должность, категория подписанта и его
    /// подразделение или направление) переходит к выбранной активной записи или к новой (<paramref name="newcomer"/>);
    /// прежняя запись освобождается по правилам импорта (<see cref="Vacate"/>).
    /// </summary>
    public async Task<(Employee? Employee, DirectoryProblem? Problem)> ReplaceAsync(
        Guid holderId, Guid? successorId, EmployeeData? newcomer, Guid by, CancellationToken ct)
    {
        var holder = await EmployeesWithDirections.SingleOrDefaultAsync(e => e.Id == holderId && e.IsActive, ct);
        if (holder is null) return (null, NotFound());
        if (holder.OfficialDesignation is null && holder.SignatoryRole is null)
            return (null, new(DirectoryProblemKind.Invalid, "У записи нет должности",
                "Сменить сотрудника можно только на должности с официальным названием или категорией подписанта."));

        Employee successor;
        if (successorId is Guid sid)
        {
            if (sid == holderId) return (null, new(DirectoryProblemKind.Invalid, "Тот же сотрудник", "Выберите другого сотрудника."));
            var found = await EmployeesWithDirections.SingleOrDefaultAsync(e => e.Id == sid && e.IsActive, ct);
            if (found is null) return (null, NotFound());
            if (found.OfficialDesignation is not null || found.SignatoryRole is not null)
                return (null, new(DirectoryProblemKind.Conflict, "Сотрудник уже на должности",
                    $"«{found.ShortName}» занимает место «{found.OfficialDesignation ?? SignatoryRoles.Title(found.SignatoryRole!)}»."));
            successor = found;
        }
        else if (newcomer is not null)
        {
            if (Validate(newcomer with { OfficialDesignation = null, SignatoryRole = null }) is { } invalid) return (null, invalid);
            successor = new Employee { CanLogin = false, CreatedAt = clock.GetUtcNow() };
            Fill(successor, newcomer with { OfficialDesignation = null, SignatoryRole = null });
            db.Employees.Add(successor);
        }
        else return (null, new(DirectoryProblemKind.Invalid, "Не выбран сотрудник", "Выберите запись справочника или введите нового сотрудника."));

        var now = clock.GetUtcNow();
        var holderBefore = Snapshot(holder);
        var successorBefore = db.Entry(successor).State == EntityState.Added ? null : Snapshot(successor);
        var seat = (designation: holder.OfficialDesignation, position: holder.Position, role: holder.SignatoryRole,
            department: holder.DepartmentId, institute: holder.InstituteId, directions: DirectionIds(holder));

        // Два сохранения внутри одной транзакции: при отказе (например, конфликт email нового сотрудника)
        // прежний держатель не остаётся снятым без преемника.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        Vacate(holder, now);
        // Уникальные индексы должности и места подписанта: прежнюю запись освободить до того, как место займёт новая.
        await db.SaveChangesAsync(ct);

        successor.OfficialDesignation = seat.designation;
        successor.Position = seat.position;
        successor.SignatoryRole = seat.role;
        if (seat.role is not null) (successor.DepartmentId, successor.InstituteId) = (seat.department, seat.institute);
        successor.IsActive = true;
        SetDirections(successor, seat.directions);
        successor.UpdatedAt = now;
        Audit(AuditEvents.EmployeeReplaced, holder.Id, by, holderBefore, Snapshot(holder));
        Audit(successorBefore is null ? AuditEvents.EmployeeCreated : AuditEvents.EmployeeReplaced, successor.Id, by, successorBefore,
            Snapshot(successor));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return (successor, null);
    }

    // Проверка и перенос полей: неверные данные — 422, конфликт с другой активной записью — 409.
    private async Task<DirectoryProblem?> ApplyAsync(Employee employee, EmployeeData data, CancellationToken ct)
    {
        if (Validate(data) is { } invalid) return invalid;
        var email = Trim(data.Email);
        // Связанный адрес не приходит от методиста и сохраняется вместе с учётной записью.
        if (employee.IdentitySubject is not null && email is not null && email != employee.Email)
            return new(DirectoryProblemKind.Invalid, "Email учётной записи не меняется здесь",
                "Запись связана с учётной записью: её email — адрес входа.");
        if (employee.IdentitySubject is null && email is not null && await db.Employees.AnyAsync(e => e.Email == email && e.Id != employee.Id, ct))
            return new(DirectoryProblemKind.Conflict, "Email уже в справочнике", $"Email {email} уже у другой записи справочника.");
        if (data.DepartmentId is Guid d && !await db.Departments.AnyAsync(x => x.Id == d, ct) ||
            data.InstituteId is Guid i && !await db.Institutes.AnyAsync(x => x.Id == i, ct))
            return new(DirectoryProblemKind.Invalid, "Подразделение не найдено", "Кафедра или институт отсутствуют в справочнике.");
        var directionIds = data.DirectionIds?.Distinct().Order().ToArray() ?? [];
        if (directionIds.Length > 0 && await db.StudyDirections.CountAsync(x => directionIds.Contains(x.Id), ct) != directionIds.Length)
            return new(DirectoryProblemKind.Invalid, "Направление не найдено", "Одного из направлений подготовки нет в справочнике.");
        if (employee.IsActive && await ConflictAsync(employee.Id, Trim(data.OfficialDesignation), data.SignatoryRole,
                data.DepartmentId, data.InstituteId, directionIds, ct) is { } conflict)
            return conflict;
        Fill(employee, data);
        SetDirections(employee, directionIds);
        return null;
    }

    /// <summary>
    /// Данные записи сами по себе: «Фамилия И. О.» обязательна, категория — из <see cref="SignatoryRoles"/> и согласована
    /// с оргструктурой (как <c>ck_users_signatory_scope</c>): заведующий — с кафедрой,
    /// директор — с институтом и без кафедры, председатель УМК — с направлениями подготовки и без кафедры и института,
    /// остальные категории — без подразделения. Направления нет ни у кого, кроме председателя УМК.
    /// </summary>
    public static DirectoryProblem? Validate(EmployeeData data)
    {
        if (string.IsNullOrWhiteSpace(data.ShortName))
            return new(DirectoryProblemKind.Invalid, "Не указаны фамилия и инициалы", "Поле «Фамилия И. О.» обязательно.");
        foreach (var (label, value, limit) in new (string, string?, int)[]
        {
            ("Фамилия И. О.", data.ShortName, 255), ("ФИО", data.FullName, 255),
            ("Имя для документов", data.NameForDocument, 255), ("Email", data.Email, 255),
            ("Должность", data.Position, 255), ("Наименование подписанта", data.OfficialDesignation, 255),
            ("Учёная степень", data.AcademicDegree, 100)
        })
            if (Trim(value)?.Length > limit)
                return new(DirectoryProblemKind.Invalid, "Поле слишком длинное", $"Поле «{label}» — до {limit} символов.");
        var hasDirections = data.DirectionIds is { Length: > 0 };
        if (data.SignatoryRole is not { } role)
            return hasDirections ? ExtraDirection("Направления указываются только у председателя УМК.") : null;
        if (!SignatoryRoles.All.Contains(role))
            return new(DirectoryProblemKind.Invalid, "Неизвестная категория подписанта", $"Категории «{role}» нет.");
        return role switch
        {
            SignatoryRoles.DepartmentHead or SignatoryRoles.DepartmentHeadActing when data.DepartmentId is null =>
                new(DirectoryProblemKind.Invalid, "Не выбрана кафедра", $"{SignatoryRoles.Title(role)} — с кафедрой."),
            SignatoryRoles.InstituteDirector when data.InstituteId is null || data.DepartmentId is not null =>
                new(DirectoryProblemKind.Invalid, "Не выбран институт", "Директор института — с институтом и без кафедры."),
            SignatoryRoles.UmkChair when !hasDirections =>
                new(DirectoryProblemKind.Invalid, "Не выбрано направление", "Выберите хотя бы одно направление подготовки."),
            SignatoryRoles.UmkChair when data.DepartmentId is not null || data.InstituteId is not null =>
                new(DirectoryProblemKind.Invalid, "Лишнее подразделение",
                    $"{SignatoryRoles.Title(role)} — с направлениями подготовки, без кафедры и института."),
            _ when hasDirections && role != SignatoryRoles.UmkChair =>
                ExtraDirection("Направления указываются только у председателя УМК."),
            _ when SignatoryRoles.WithoutUnit.Contains(role) && (data.DepartmentId is not null || data.InstituteId is not null) =>
                new(DirectoryProblemKind.Invalid, "Лишнее подразделение",
                    $"{SignatoryRoles.Title(role)} — подписант уровня университета, без кафедры и института."),
            _ => null
        };

        static DirectoryProblem ExtraDirection(string detail) => new(DirectoryProblemKind.Invalid, "Лишнее направление", detail);
    }

    // Официальное название и место подписанта — свободны среди других активных записей.
    private async Task<DirectoryProblem?> ConflictAsync(
        Guid id, string? designation, string? role, Guid? departmentId, Guid? instituteId, Guid[] directionIds, CancellationToken ct)
    {
        if (designation is not null &&
            await db.Employees.Where(e => e.Id != id && e.IsActive && e.OfficialDesignation == designation)
                .Select(e => e.ShortName).FirstOrDefaultAsync(ct) is { } holder)
            return new(DirectoryProblemKind.Conflict, "Официальное название занято",
                $"«{designation}» уже у активной записи «{holder}». Чтобы передать должность, используйте «Сменить сотрудника на должности».");
        if (role == SignatoryRoles.UmkChair)
            return await UmkChairConflictAsync(db, id, directionIds, ct);
        if (SeatOf(role, departmentId, instituteId) is not null)
        {
            var sameRole = db.Employees.Where(e => e.Id != id && e.IsActive && e.SignatoryRole == role);
            var other = await (role switch
            {
                SignatoryRoles.InstituteDirector => sameRole.Where(e => e.InstituteId == instituteId),
                _ => sameRole.Where(e => e.DepartmentId == departmentId)
            }).Select(e => e.ShortName).FirstOrDefaultAsync(ct);
            if (other is not null)
                return new(DirectoryProblemKind.Conflict, "Место подписанта занято",
                    $"{SignatoryRoles.Title(role!)} этого подразделения — «{other}». Одно место подписанта на кафедру и на институт.");
        }
        return null;
    }

    public static async Task<DirectoryProblem?> UmkChairConflictAsync(
        AppDbContext db, Guid employeeId, Guid[] directionIds, CancellationToken ct)
    {
        if (directionIds.Length == 0) return null;
        var other = await db.Set<EmployeeUmkChairDirection>()
            .Where(x => x.IsActive && x.EmployeeId != employeeId && directionIds.Contains(x.DirectionId))
            .OrderBy(x => x.Direction.Code).ThenBy(x => x.DirectionId)
            .Select(x => new { x.Direction.Code, x.Direction.Name, x.Employee.ShortName })
            .FirstOrDefaultAsync(ct);
        return other is null ? null : new(DirectoryProblemKind.Conflict, "Место подписанта занято",
            $"Председатель УМК направления «{other.Code} {other.Name}» — «{other.ShortName}». Один действующий председатель на направление подготовки.");
    }

    private static Guid[] DirectionIds(Employee employee) =>
        employee.UmkChairDirections.Select(x => x.DirectionId).Order().ToArray();

    private static void SetDirections(Employee employee, Guid[] directionIds)
    {
        foreach (var link in employee.UmkChairDirections.Where(x => !directionIds.Contains(x.DirectionId)).ToArray())
            employee.UmkChairDirections.Remove(link);
        var existing = DirectionIds(employee);
        foreach (var id in directionIds.Except(existing))
            employee.UmkChairDirections.Add(new() { EmployeeId = employee.Id, DirectionId = id, IsActive = employee.IsActive });
    }

    private static void Fill(Employee employee, EmployeeData data)
    {
        employee.ShortName = data.ShortName.Trim();
        // Подпись в документах по умолчанию — из «Фамилия И. О.»; администратор может её поправить.
        employee.NameForDocument = Trim(data.NameForDocument) ?? PersonNames.NameForDocument(employee.ShortName) ?? employee.ShortName;
        employee.FullName = Trim(data.FullName);
        if (employee.IdentitySubject is null) employee.Email = Trim(data.Email);
        employee.Position = Trim(data.Position);
        employee.AcademicDegree = Trim(data.AcademicDegree);
        employee.OfficialDesignation = Trim(data.OfficialDesignation);
        employee.SignatoryRole = data.SignatoryRole;
        (employee.DepartmentId, employee.InstituteId) = data.SignatoryRole is { } r && SignatoryRoles.WithoutUnit.Contains(r)
            ? (null, null)
            : (data.DepartmentId, data.SignatoryRole == SignatoryRoles.InstituteDirector ? data.InstituteId : data.DepartmentId is null ? data.InstituteId : null);
    }

    private static string? Trim(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static DirectoryProblem NotFound() =>
        new(DirectoryProblemKind.NotFound, "Запись справочника не найдена", "Возможно, она изменена в другой вкладке — обновите страницу.");

    private static object Snapshot(Employee e) => new
    {
        e.ShortName, e.NameForDocument, e.FullName, e.Email, e.Position, e.AcademicDegree, e.OfficialDesignation, e.SignatoryRole,
        e.DepartmentId, e.InstituteId, DirectionIds = DirectionIds(e), e.IsActive
    };

    private void Audit(string type, Guid employeeId, Guid by, object? before, object after) =>
        db.AuditLog.Add(new AuditLogEntry
        {
            UserId = by, EventType = type, EntityType = AuditEntities.Employee, EntityId = employeeId, OccurredAt = clock.GetUtcNow(),
            Payload = JsonSerializer.Serialize(new { before, after }, Json)
        });
}
