namespace RpdFos.Web.Help;

/// <summary>Раздел справки: руководство (имя файла docs/manuals без .md) и якорь раздела.</summary>
public sealed record HelpSection(string Manual, string Anchor)
{
    /// <summary>Адрес раздела в справке хоста.</summary>
    public string Url => $"/help/{Manual}#{Anchor}";
}

/// <summary>
/// Соответствие «страница → раздел руководства» для кнопки «?» (этап 8, B12; FR-HLP-02) — единственное в коде. Им пользуются
/// шапка клиента и страницы входа хоста. У страницы — правила по ролям: берётся первое, роль которого есть у пользователя;
/// правило без роли — для остальных и для вошедших без роли. Тест сверяет карту со страницами приложения и якорями руководств.
/// </summary>
public static class HelpMap
{
    public const string Teacher = "teacher";
    public const string Methodist = "methodist";
    public const string Sysadmin = "sysadmin";

    /// <summary>Руководства справки по порядку оглавления.</summary>
    public static IReadOnlyList<string> Manuals { get; } = [Teacher, Methodist, Sysadmin];

    private sealed record Rule(string? Role, HelpSection Section);

    private static Rule For(string role, string manual, string anchor) => new(role, new(manual, anchor));
    private static Rule Others(string manual, string anchor) => new(null, new(manual, anchor));

    // Шаблоны адресов — как в @page клиента и в маршрутах Razor Pages хоста.
    private static readonly IReadOnlyDictionary<string, Rule[]> Pages = new Dictionary<string, Rule[]>(StringComparer.OrdinalIgnoreCase)
    {
        // Клиент
        ["/"] = [For("methodist", Methodist, "purpose"), For("admin", Sysadmin, "admin"), Others(Teacher, "purpose")],
        ["/documents"] = [For("methodist", Methodist, "my-documents"), Others(Teacher, "documents-list")],
        ["/documents/new"] = [Others(Teacher, "create")],
        // Документ один и тот же, а действия у ролей разные: методист проверяет, автор правит, согласующий читает.
        ["/documents/{Id:guid}"] = [For("methodist", Methodist, "review-document"), For("teacher", Teacher, "editor"),
            For("approver", Teacher, "approver-read"), For("admin", Sysadmin, "admin-status"), Others(Teacher, "reading")],
        ["/review"] = [Others(Methodist, "review-queue")],
        ["/approvals"] = [Others(Teacher, "approver-queue")],
        // Преподавателю и согласующему шаблоны открыты только для просмотра — об этом раздел о ролях.
        ["/templates"] = [For("methodist", Methodist, "templates-list"), For("admin", Methodist, "templates-list"), Others(Teacher, "roles")],
        ["/templates/new"] = [Others(Methodist, "template-create")],
        ["/templates/{Id:guid}"] = [For("methodist", Methodist, "templates"), For("admin", Methodist, "templates"), Others(Teacher, "roles")],
        ["/assignments"] = [Others(Methodist, "assignments")],
        ["/imports"] = [Others(Methodist, "import")],
        ["/users"] = [Others(Sysadmin, "admin-users")],
        ["/directory"] = [For("admin", Sysadmin, "admin-employees"), For("methodist", Methodist, "employees"), Others(Teacher, "roles")],
        ["/departments"] = [Others(Sysadmin, "admin-departments")],
        ["/audit"] = [Others(Sysadmin, "admin-audit")],
        ["/profile"] = [Others(Teacher, "profile")],
        ["/not-found"] = [Others(Teacher, "messages")],
        ["/authentication/{action}"] = [Others(Teacher, "login")],
        // Хост: вход и пароль — до входа, роли неизвестны.
        ["/Account/Login"] = [Others(Teacher, "login")],
        ["/Account/ForgotPassword"] = [Others(Teacher, "forgot-password")],
        ["/Account/SetPassword"] = [Others(Teacher, "first-login")],
        ["/Account/ChangePassword"] = [Others(Teacher, "change-password")],
        ["/Account/ConfirmEmail"] = [Others(Teacher, "change-email")],
        ["/Account/AccessDenied"] = [Others(Teacher, "roles")]
    };

    /// <summary>Для адреса, которого нет в карте: описание системы.</summary>
    public static HelpSection Default { get; } = new(Teacher, "purpose");

    /// <summary>Шаблоны адресов всех страниц карты.</summary>
    public static IReadOnlyCollection<string> Routes => Pages.Keys.ToList();

    /// <summary>Разделы, на которые может вести страница, — для проверки якорей.</summary>
    public static IEnumerable<HelpSection> SectionsOf(string route) => Pages[route].Select(r => r.Section);

    /// <summary>Раздел справки для адреса страницы (с запросом или без) и ролей пользователя.</summary>
    public static HelpSection For(string path, Func<string, bool> isInRole)
    {
        var segments = Segments(path);
        var rules = Pages.FirstOrDefault(p => Matches(Segments(p.Key), segments)).Value;
        return rules?.FirstOrDefault(r => r.Role is null || isInRole(r.Role))?.Section ?? Default;
    }

    private static string[] Segments(string path) =>
        path.Split('?', '#')[0].Split('/', StringSplitOptions.RemoveEmptyEntries);

    // Литерал сравнивается без учёта регистра (так маршрутизирует и ASP.NET Core), параметр — любой сегмент, :guid — только Guid.
    private static bool Matches(string[] template, string[] path) =>
        template.Length == path.Length && template.Zip(path).All(p => p.First switch
        {
            ['{', .., '}'] t when t.EndsWith(":guid}", StringComparison.Ordinal) => Guid.TryParse(p.Second, out _),
            ['{', .., '}'] => true,
            var literal => string.Equals(literal, p.Second, StringComparison.OrdinalIgnoreCase)
        });
}
