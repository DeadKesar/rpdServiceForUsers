using System.Security.Cryptography;
using Carter;
using OfficeArchive = DisciplineDataExtractor.OfficeArchive;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using RpdFos.Api.Infrastructure;
using RpdFos.Core.Data;
using RpdFos.Core.Data.Entities;
using RpdFos.Core.Directory;
using RpdFos.Core.Import;

namespace RpdFos.Api.Features.Directory;

/// <summary>
/// Срез «Справочник сотрудников»: поиск записей по началу фамилии.
/// <list type="bullet">
/// <item>Администратору — записи без учётной записи: при создании учётной записи её привязывают к существующей записи
/// (заведующий или директор из файла должностей входит «самим собой», а не новой записью справочника).</item>
/// <item>Авторам документов — все активные записи, с учётной записью и без: составитель РПД может и не входить
/// в систему.</item>
/// <item>Методисту и администратору при передаче документа (этап 7, A9) — записи с действующей учётной записью
/// преподавателя.</item>
/// </list>
/// </summary>
public class DirectoryModule : ICarterModule
{
    private const int MaxResults = 20;

    public void AddRoutes(IEndpointRouteBuilder app)
    {
        var directoryGroup = app.MapGroup("/api/admin/directory").WithTags("Directory");
        var admin = directoryGroup.MapGroup("").RequireAuthorization(Policies.Admin);
        var editors = directoryGroup.MapGroup("").RequireAuthorization(Policies.MethodistOrAdmin);

        admin.MapGet("/", async (string? surname, AppDbContext db, CancellationToken ct) =>
        {
            var query = BySurname(db.Employees.Where(e => e.IsActive && e.IdentitySubject == null), surname);
            return await DirectoryRecordItem.Project(query.OrderBy(e => e.ShortName).Take(MaxResults), db).ToListAsync(ct);
        });

        // Страница «Справочник сотрудников» (этап 5.2, S-51): записи, правка, деактивация, смена человека на должности,
        // загрузка файла должностей. Правила — в ядре (EmployeeDirectory, EmployeeImport).
        editors.MapGet("/records", Records);
        editors.MapGet("/units", Units);
        editors.MapPost("/records", Create);
        editors.MapPut("/records/{id:guid}", Update);
        editors.MapPost("/records/{id:guid}/deactivate", (Guid id, HttpContext http, AppDbContext db, DirectoryAccounts accounts,
            EmployeeDirectory directory, CancellationToken ct) => SetActive(id, false, http, db, accounts, directory, ct));
        editors.MapPost("/records/{id:guid}/activate", (Guid id, HttpContext http, AppDbContext db, DirectoryAccounts accounts,
            EmployeeDirectory directory, CancellationToken ct) => SetActive(id, true, http, db, accounts, directory, ct));
        editors.MapPost("/records/{id:guid}/replace", Replace);
        admin.MapPost("/imports", UploadPositions).Accepts<IFormFile>("multipart/form-data");
        admin.MapGet("/imports/last", LastImport);
        admin.MapGet("/imports/{id:guid}", Import);

        var authors = app.MapGroup("/api/directory").WithTags("Directory").RequireAuthorization(Policies.DocumentAuthors);

        // Составители документа: подпись для документа и должность копируются в лист согласования, кафедра — чтобы
        // различить однофамильцев.
        authors.MapGet("/", async (string? surname, AppDbContext db, CancellationToken ct) =>
        {
            var query = BySurname(db.Employees.Where(e => e.IsActive), surname);
            return await Persons(query.OrderBy(e => e.ShortName).Take(MaxResults), db).ToListAsync(ct);
        });

        // Кандидаты в новые авторы документа (этап 7, A9; FR-DOC-15) — методисту и администратору: записи с действующей
        // учётной записью преподавателя. Группа пускает всех авторов, а этот поиск — только тех, кто передаёт документы.
        authors.MapGet("/teachers", async (string? surname, AppDbContext db, DirectoryAccounts accounts, CancellationToken ct) =>
        {
            var teachers = (await accounts.ActiveHoldersOfAsync(AppRoles.Teacher, ct)).ToList();
            var query = BySurname(db.Employees.Where(e => teachers.Contains(e.Id)), surname);
            return await Persons(query.OrderBy(e => e.ShortName).Take(MaxResults), db).ToListAsync(ct);
        }).RequireAuthorization(Policies.MethodistOrAdmin);
    }

    private static IQueryable<DirectoryPersonItem> Persons(IQueryable<Employee> query, AppDbContext db) =>
        query.Select(e => new DirectoryPersonItem(
            e.Id, e.ShortName, e.NameForDocument, e.Position,
            db.Departments.Where(d => d.Id == e.DepartmentId).Select(d => d.ShortName).FirstOrDefault()));

    // Записи справочника: фамилия (начало), категория подписанта, неактивные — по флажку.
    private static async Task<List<DirectoryEntry>> Records(
        string? surname, string? role, bool? inactive, HttpContext http, AppDbContext db, CancellationToken ct)
    {
        var query = BySurname(db.Employees.AsQueryable(), surname);
        if (inactive != true) query = query.Where(e => e.IsActive);
        if (!string.IsNullOrEmpty(role)) query = query.Where(e => e.SignatoryRole == role);
        return await DirectoryEntry.ListAsync(query.OrderBy(e => e.ShortName), db, http.User.IsInRole(AppRoles.Admin), ct);
    }

    // Для формы: кафедры, институты, направления подготовки и категории подписантов с русскими названиями.
    private static async Task<DirectoryUnits> Units(AppDbContext db, CancellationToken ct) => new(
        await db.Departments.OrderBy(d => d.Name).Select(d => new UnitItem(d.Id, d.Name, d.ShortName)).ToListAsync(ct),
        await db.Institutes.OrderBy(i => i.Name).Select(i => new UnitItem(i.Id, i.Name, i.ShortName ?? i.Code)).ToListAsync(ct),
        SignatoryRoles.All.Select(r => new RoleItem(r, SignatoryRoles.Title(r),
            r is SignatoryRoles.DepartmentHead or SignatoryRoles.DepartmentHeadActing ? "department"
            : r == SignatoryRoles.InstituteDirector ? "institute"
            : r == SignatoryRoles.UmkChair ? "direction" : "none")).ToList(),
        await db.StudyDirections.OrderBy(d => d.Code).Select(d => new DirectionItem(d.Id, d.Code, d.Name)).ToListAsync(ct));

    private static async Task<IResult> Create(EmployeeRequest rq, HttpContext http, AppDbContext db, DirectoryAccounts accounts,
        EmployeeDirectory directory, CancellationToken ct)
    {
        if (await accounts.FindIdAsync(http.User, ct) is not Guid by) return NoDirectoryRecord();
        var (employee, problem) = await directory.CreateAsync(rq.ToData(), by, ct);
        return await ResultAsync(employee, problem, http, db, ct, created: true);
    }

    private static async Task<IResult> Update(Guid id, EmployeeRequest rq, HttpContext http, AppDbContext db,
        DirectoryAccounts accounts, EmployeeDirectory directory, CancellationToken ct)
    {
        if (await accounts.FindIdAsync(http.User, ct) is not Guid by) return NoDirectoryRecord();
        var (employee, problem) = await directory.UpdateAsync(id, rq.ToData(), by, ct);
        return await ResultAsync(employee, problem, http, db, ct);
    }

    private static async Task<IResult> SetActive(Guid id, bool active, HttpContext http, AppDbContext db,
        DirectoryAccounts accounts, EmployeeDirectory directory, CancellationToken ct)
    {
        if (await accounts.FindIdAsync(http.User, ct) is not Guid by) return NoDirectoryRecord();
        var (employee, problem) = await directory.SetActiveAsync(id, active, by, http.User.IsInRole(AppRoles.Admin), ct);
        return await ResultAsync(employee, problem, http, db, ct);
    }

    private static async Task<IResult> Replace(Guid id, ReplaceRequest rq, HttpContext http, AppDbContext db,
        DirectoryAccounts accounts, EmployeeDirectory directory, CancellationToken ct)
    {
        if (await accounts.FindIdAsync(http.User, ct) is not Guid by) return NoDirectoryRecord();
        var (employee, problem) = await directory.ReplaceAsync(id, rq.SuccessorId, rq.Newcomer?.ToData(), by, ct);
        return await ResultAsync(employee, problem, http, db, ct, save: false);
    }

    // Сохранить и вернуть запись или отказ: 404, 422 — неверные данные, 409 — конфликт с другой записью.
    private static async Task<IResult> ResultAsync(Employee? employee, DirectoryProblem? problem, HttpContext http, AppDbContext db,
        CancellationToken ct, bool created = false, bool save = true)
    {
        if (problem is not null)
            return Results.Problem(statusCode: problem.Kind switch
            {
                DirectoryProblemKind.Forbidden => StatusCodes.Status403Forbidden,
                DirectoryProblemKind.NotFound => StatusCodes.Status404NotFound,
                DirectoryProblemKind.Conflict => StatusCodes.Status409Conflict,
                _ => StatusCodes.Status422UnprocessableEntity
            }, title: problem.Title, detail: problem.Detail);
        if (save) await db.SaveChangesAsync(ct);
        var entry = (await DirectoryEntry.ListAsync(db.Employees.Where(e => e.Id == employee!.Id), db,
            http.User.IsInRole(AppRoles.Admin), ct)).Single();
        return created ? Results.Created($"/api/admin/directory/records/{entry.Id}", entry) : Results.Ok(entry);
    }

    // Загрузка файла должностей (только администратор): файл — в uploaded_files, разбор — в фоне, очередь parsing.
    private static async Task<IResult> UploadPositions(HttpRequest request, AppDbContext db, DirectoryAccounts accounts,
        IBackgroundJobClient jobs, IConfiguration config, TimeProvider clock, CancellationToken ct)
    {
        if (await accounts.FindIdAsync(request.HttpContext.User, ct) is not Guid by) return NoDirectoryRecord();
        var (form, formRefusal) = await UploadForm.ReadAsync(request, ct);
        if (formRefusal is not null) return formRefusal;
        var file = form.Files.GetFile("file");
        var maxBytes = config.GetValue("Imports:MaxFileBytes", 10L * 1024 * 1024);
        if (file is null)
            return Results.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: "Файл не выбран",
                detail: "Нужен файл должностей .xlsx.");
        var name = UploadForm.FileName(file);
        if (!UploadForm.HasValidMetadata(file, name))
            return Results.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: "Недопустимое имя или тип файла");
        if (!string.Equals(Path.GetExtension(name), ".xlsx", StringComparison.OrdinalIgnoreCase))
            return Results.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: "Нужен файл .xlsx",
                detail: $"Загружен «{name}».");
        if (file.Length == 0 || file.Length > maxBytes)
            return Results.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: "Недопустимый размер файла",
                detail: $"Размер {file.Length} байт, допустимо от 1 до {maxBytes}.");

        byte[] content;
        await using (var stream = file.OpenReadStream())
        using (var buffer = new MemoryStream())
        {
            await stream.CopyToAsync(buffer, ct);
            content = buffer.ToArray();
        }
        if (!OfficeArchive.HasSignature(content))
            return Results.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: "Файл не читается как книга Excel");
        var checksum = Convert.ToHexStringLower(SHA256.HashData(content));
        var now = clock.GetUtcNow();
        // Тот же файл уже загружался — используется сохранённый.
        var fileId = await db.UploadedFiles.Where(f => f.Checksum == checksum && f.FileType == UploadedFileTypes.Employees)
            .Select(f => (Guid?)f.Id).FirstOrDefaultAsync(ct);
        if (fileId is null)
        {
            var uploaded = new UploadedFile
            {
                UploadedBy = by, FileType = UploadedFileTypes.Employees, OriginalName = name,
                Content = content, MimeType = file.ContentType, SizeBytes = content.Length, Checksum = checksum, UploadedAt = now
            };
            db.UploadedFiles.Add(uploaded);
            fileId = uploaded.Id;
        }
        var run = new DirectoryImport { StartedBy = by, FileId = fileId.Value, StartedAt = now };
        db.DirectoryImports.Add(run);
        db.AuditLog.Add(AuditLogEntry.ForImport(run.Id, [name], by, now));
        await db.SaveChangesAsync(ct);

        jobs.Enqueue<DirectoryImportJob>(JobQueues.Parsing, job => job.RunAsync(run.Id, CancellationToken.None));
        return Results.Accepted($"/api/admin/directory/imports/{run.Id}", await ImportItem.QueryAsync(db, run.Id, ct));
    }

    private static async Task<IResult> LastImport(AppDbContext db, CancellationToken ct) =>
        await db.DirectoryImports.OrderByDescending(r => r.StartedAt).Select(r => (Guid?)r.Id).FirstOrDefaultAsync(ct) is Guid id
            ? Results.Ok(await ImportItem.QueryAsync(db, id, ct))
            : Results.NoContent();

    private static async Task<IResult> Import(Guid id, AppDbContext db, CancellationToken ct) =>
        await ImportItem.QueryAsync(db, id, ct) is { } item
            ? Results.Ok(item)
            : Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "Загрузка не найдена");

    private static IResult NoDirectoryRecord() =>
        Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Нет записи в справочнике сотрудников",
            detail: "Учётная запись не связана со справочником сотрудников.");

    // Поиск по началу фамилии («Фамилия И. О.»), без учёта регистра; пустой запрос — первые по алфавиту.
    private static IQueryable<Employee> BySurname(IQueryable<Employee> query, string? surname)
    {
        if (string.IsNullOrWhiteSpace(surname)) return query;
        var prefix = surname.Trim().ToLower();
        return query.Where(e => e.ShortName.ToLower().StartsWith(prefix));
    }
}

/// <summary>Запись справочника сотрудников: ФИО, должность и место, кафедра (сокращение).</summary>
public record DirectoryRecordItem(
    Guid Id, string ShortName, string? FullName, string? Position, string? OfficialDesignation, string? Department, bool IsActive)
{
    public static IQueryable<DirectoryRecordItem> Project(IQueryable<Employee> query, AppDbContext db) =>
        query.Select(e => new DirectoryRecordItem(
            e.Id, e.ShortName, e.FullName, e.Position, e.OfficialDesignation,
            db.Departments.Where(d => d.Id == e.DepartmentId).Select(d => d.ShortName).FirstOrDefault(),
            e.IsActive));
}

/// <summary>Сотрудник для выбора составителя: «Фамилия И. О.», подпись «И. О. Фамилия», должность, кафедра.</summary>
public record DirectoryPersonItem(Guid Id, string ShortName, string NameForDocument, string? Position, string? Department);

/// <summary>
/// Запись справочника для страницы администратора: «Фамилия И. О.», подпись, должность, официальное название,
/// подразделение или направления подготовки (председатель УМК), категория подписанта (код и название),
/// учётная запись (email), «активна».
/// </summary>
public record DirectoryEntry(
    Guid Id, string ShortName, string NameForDocument, string? FullName, string? Email, string? Position, string? AcademicDegree,
    string? OfficialDesignation, string? SignatoryRole, string? SignatoryRoleTitle, Guid? DepartmentId, Guid? InstituteId,
    string? Unit, string? Account, bool HasLinkedAccount, bool IsActive, List<DirectionItem> Directions)
{
    public static async Task<List<DirectoryEntry>> ListAsync(
        IQueryable<Employee> query, AppDbContext db, bool showAccount, CancellationToken ct) =>
        (await query.Select(e => new DirectoryEntry(
            e.Id, e.ShortName, e.NameForDocument, e.FullName, showAccount || e.IdentitySubject == null ? e.Email : null,
            e.Position, e.AcademicDegree, e.OfficialDesignation,
            e.SignatoryRole, null, e.DepartmentId, e.InstituteId,
            db.Departments.Where(d => d.Id == e.DepartmentId).Select(d => d.ShortName).FirstOrDefault()
                ?? db.Institutes.Where(i => i.Id == e.InstituteId).Select(i => i.ShortName ?? i.Code).FirstOrDefault(),
            showAccount && e.IdentitySubject != null ? e.Email : null, e.IdentitySubject != null, e.IsActive,
            e.UmkChairDirections.OrderBy(x => x.Direction.Code).ThenBy(x => x.Direction.Name)
                .Select(x => new DirectionItem(x.DirectionId, x.Direction.Code, x.Direction.Name)).ToList())).ToListAsync(ct))
        .Select(x => x with { SignatoryRoleTitle = x.SignatoryRole is { } r ? SignatoryRoles.Title(r) : null }).ToList();
}

/// <summary>Поля записи справочника в запросе страницы администратора.</summary>
public record EmployeeRequest(
    string ShortName, string? NameForDocument, string? FullName, string? Email, string? Position, string? AcademicDegree,
    string? OfficialDesignation, string? SignatoryRole, Guid? DepartmentId, Guid? InstituteId, Guid[]? DirectionIds = null)
{
    public EmployeeData ToData() => new(ShortName ?? "", NameForDocument, FullName, Email, Position, AcademicDegree,
        OfficialDesignation, string.IsNullOrEmpty(SignatoryRole) ? null : SignatoryRole, DepartmentId, InstituteId, DirectionIds);
}

/// <summary>Смена человека на должности: выбранная запись (<paramref name="SuccessorId"/>) или новый сотрудник.</summary>
public record ReplaceRequest(Guid? SuccessorId, EmployeeRequest? Newcomer);

public record UnitItem(Guid Id, string Name, string ShortName);

/// <summary>Направление подготовки для выбора у председателя УМК: код («09.04.04») и наименование.</summary>
public record DirectionItem(Guid Id, string Code, string Name);

/// <summary>Категория подписанта: код, название и привязка — кафедра, институт, направление подготовки или нет (none).</summary>
public record RoleItem(string Code, string Title, string Unit);

public record DirectoryUnits(
    IReadOnlyList<UnitItem> Departments, IReadOnlyList<UnitItem> Institutes, IReadOnlyList<RoleItem> Roles,
    IReadOnlyList<DirectionItem> Directions);

/// <summary>Загрузка файла должностей: файл, когда, статус, записей в файле, счётчики, замечания.</summary>
public record ImportItem(
    Guid Id, string FileName, string Status, DateTimeOffset StartedAt, DateTimeOffset? CompletedAt, int Rows, int Added, int Updated,
    int Replaced, IReadOnlyList<ImportIssue> Issues)
{
    public static async Task<ImportItem?> QueryAsync(AppDbContext db, Guid id, CancellationToken ct)
    {
        var run = await db.DirectoryImports.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct);
        if (run is null) return null;
        var name = await db.UploadedFiles.Where(f => f.Id == run.FileId).Select(f => f.OriginalName).SingleAsync(ct);
        return new(run.Id, name, run.Status, run.StartedAt, run.CompletedAt, run.RowsCount, run.AddedCount, run.UpdatedCount,
            run.ReplacedCount, ImportIssue.Deserialize(run.ErrorsLog));
    }
}
