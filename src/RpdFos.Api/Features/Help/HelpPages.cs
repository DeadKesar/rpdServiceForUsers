using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using RpdFos.Help;
using RpdFos.Web.Help;

namespace RpdFos.Api.Features.Help;

/// <summary>
/// Страницы справки (этап 8, B12): руководства docs/manuals, собранные из Markdown той же библиотекой, что и PDF, — номера
/// разделов и рисунков совпадают. Файлы копируются в вывод сборки (папка manuals); страница собирается при первом запросе.
/// </summary>
public sealed partial class HelpPages
{
    private readonly ConcurrentDictionary<string, Lazy<string>> pages = new();

    public HelpPages() : this(Path.Combine(AppContext.BaseDirectory, "manuals")) { }

    public HelpPages(string folder) => Folder = folder;

    public string Folder { get; }

    /// <summary>Страница руководства или null, если такого руководства в справке нет.</summary>
    public string? Page(string manual) =>
        HelpMap.Manuals.Contains(manual) && File.Exists(ManualPath(manual))
            ? pages.GetOrAdd(manual, m => new(() => Build(Load(m)))).Value
            : null;

    /// <summary>Оглавление справки: все руководства.</summary>
    public string Index() => pages.GetOrAdd("", _ => new(() =>
    {
        var items = string.Concat(HelpMap.Manuals.Where(m => File.Exists(ManualPath(m))).Select(m =>
            $"<li><a href=\"/help/{m}\">{WebUtility.HtmlEncode(Load(m).Title)}</a></li>"));
        return Layout("Справка", $"<main><h1>Справка</h1><ul class=\"manuals\">{items}</ul></main>");
    })).Value;

    /// <summary>Путь к снимку экрана или null: только файлы папки img с простым именем.</summary>
    public string? Image(string file)
    {
        if (!ImageName().IsMatch(file)) return null;
        var path = Path.Combine(Folder, "img", file);
        return File.Exists(path) ? path : null;
    }

    private string ManualPath(string manual) => Path.Combine(Folder, manual + ".md");

    private Manual Load(string manual) => Manual.Load(ManualPath(manual));

    private static string Build(Manual manual)
    {
        var toc = string.Concat(manual.Headings.Select(h =>
            $"<li class=\"toc{h.Level}\"><a href=\"#{h.Anchor}\">{WebUtility.HtmlEncode(h.Text)}</a></li>"));
        // Снимки — рядом со страницей (/help/img/…); ссылка на другое руководство «teacher.md#x» — на его страницу.
        var body = manual.ToHtml(image => image, Link);
        return Layout(manual.Title,
            $"<nav class=\"toc\"><a class=\"home\" href=\"/help\">Справка</a><ol>{toc}</ol></nav>" +
            $"<main><h1>{WebUtility.HtmlEncode(manual.Title)}</h1>{body}</main>");
    }

    private static string Link(string url) =>
        url.Contains("://") || url.StartsWith('#') ? url : ManualLink().Replace(url, "$1");

    private static string Layout(string title, string content) => new StringBuilder()
        .Append("<!DOCTYPE html><html lang=\"ru\"><head><meta charset=\"utf-8\">")
        .Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">")
        .Append($"<title>{WebUtility.HtmlEncode(title)} — АС создания РПД и ФОС</title><style>{Css}</style></head>")
        .Append($"<body>{content}</body></html>")
        .ToString();

    // Оглавление слева прокручивается отдельно; раздел, на который вела «?», подсвечивается.
    private const string Css =
        "body{margin:0;font:16px/1.5 system-ui,sans-serif;color:#212529;display:flex}" +
        "nav.toc{position:sticky;top:0;height:100vh;overflow:auto;width:300px;flex:none;box-sizing:border-box;padding:16px;" +
        "background:#f5f6f8;border-right:1px solid #dee2e6;font-size:14px}" +
        "nav.toc ol{list-style:none;padding:0;margin:8px 0 0}nav.toc li.toc3{padding-left:16px}nav.toc li.toc2{margin-top:8px;font-weight:600}" +
        "nav.toc a{color:#0b5394;text-decoration:none}nav.toc a:hover{text-decoration:underline}nav.toc .home{font-weight:600}" +
        "main{max-width:900px;padding:16px 32px 64px;min-width:0}" +
        "h2,h3{scroll-margin-top:12px}:target{background:#fff3cd;outline:6px solid #fff3cd}" +
        "figure{margin:16px 0}figure img{max-width:100%;border:1px solid #dee2e6}figcaption{font-size:14px;color:#555}" +
        "table{border-collapse:collapse;margin:12px 0}th,td{border:1px solid #ccc;padding:4px 8px;vertical-align:top}" +
        "code{background:#f1f3f5;padding:0 3px;border-radius:3px}pre{background:#f1f3f5;padding:8px;overflow:auto}" +
        "@media (max-width:800px){body{display:block}nav.toc{position:static;height:auto;width:auto}}";

    [GeneratedRegex(@"^([a-z]+)\.md(?=$|#)")]
    private static partial Regex ManualLink();

    [GeneratedRegex(@"^[a-z0-9-]+\.png$")]
    private static partial Regex ImageName();
}
