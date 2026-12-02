using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Ganss.Xss;

namespace RpdFos.Core.Documents;

/// <summary>
/// Санитайзер форматированного текста документа (NFR-SEC-10) — только на сервере, клиенту не доверяем.
/// Белый список: абзацы, перенос строки, полужирный, курсив, маркированный и нумерованный списки, таблицы
/// (строки, ячейки, объединение ячеек) и рисунки (только собственный адрес, размер, описание) — без стилей, ссылок и
/// прочих атрибутов. Остальная разметка снимается,
/// текст внутри неё сохраняется (вставка из Word не теряет слов); содержимое исполняемых и служебных элементов
/// удаляется целиком.
/// </summary>
public sealed partial class RichTextSanitizer
{
    public static readonly IReadOnlySet<string> AllowedTags = new HashSet<string>
    {
        "p", "br", "strong", "b", "em", "i", "ul", "ol", "li",
        // Группы строк — не ради оформления: разбор HTML (браузер, редактор) создаёт их сам, и без них структура
        // таблицы после повторного разбора менялась бы.
        "table", "thead", "tbody", "tfoot", "tr", "th", "td",
        // Рисунок (этап 7, B4а): адрес, размер и описание проверяет Images; остальные атрибуты снимаются.
        "img"
    };

    /// <summary>
    /// Наибольшее число столбцов или строк, которое занимает ячейка. Больше — не таблица, а ошибка: печать
    /// строит сетку по этим числам, а в Word не больше 63 столбцов.
    /// </summary>
    public const int MaxSpan = 100;

    private static readonly string[] SpanAttributes = ["colspan", "rowspan"];

    /// <summary>Наибольший размер рисунка в разметке, точек: как наибольшая сторона принимаемого файла.</summary>
    public const int MaxImageSide = ImageFiles.MaxSide;

    private const int MaxAltLength = 500;

    // Адрес рисунка целиком: только собственный путь системы и номер; внешние адреса, data: и file: не подходят.
    [GeneratedRegex("^/api/images/[0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}$", RegexOptions.CultureInvariant)]
    private static partial Regex ImageAddress();

    // Их содержимое — не текст документа: код, стили, встроенные объекты.
    private static readonly HashSet<string> DroppedWithContent =
        ["script", "style", "template", "noscript", "iframe", "object", "embed", "svg", "math", "head", "title"];

    [GeneratedRegex(@"font-weight\s*:\s*(bold|bolder|[6-9]00)", RegexOptions.IgnoreCase)]
    private static partial Regex BoldStyle();

    [GeneratedRegex(@"font-style\s*:\s*(italic|oblique)", RegexOptions.IgnoreCase)]
    private static partial Regex ItalicStyle();

    // Только цифры ASCII: «٢» или «2;x» — не число для объединения ячеек.
    [GeneratedRegex("^[0-9]{1,3}$")]
    private static partial Regex Digits();

    [GeneratedRegex("^[0-9]{1,5}$")]
    private static partial Regex Digits5();

    private readonly HtmlSanitizer _sanitizer;

    public RichTextSanitizer()
    {
        _sanitizer = new HtmlSanitizer();
        _sanitizer.AllowedTags.Clear();
        _sanitizer.AllowedTags.UnionWith(AllowedTags);
        _sanitizer.AllowedAttributes.Clear();
        // Список атрибутов общий для всех элементов; «только у ячеек и только числом» проверяет Tables.
        _sanitizer.AllowedAttributes.UnionWith(SpanAttributes);
        // Атрибуты рисунка: «только у img» и значения проверяет Images — так же, как объединение ячеек у Tables.
        _sanitizer.AllowedAttributes.UnionWith(["src", "width", "height", "alt"]);
        _sanitizer.AllowedCssProperties.Clear();
        _sanitizer.AllowedAtRules.Clear();
        _sanitizer.AllowedClasses.Clear();
        _sanitizer.AllowedSchemes.Clear();
        _sanitizer.UriAttributes.Clear();
        _sanitizer.KeepChildNodes = true;
        _sanitizer.RemovingTag += (_, e) =>
        {
            if (DroppedWithContent.Contains(e.Tag.LocalName)) e.Tag.InnerHtml = "";
        };
    }

    /// <summary>
    /// Безопасная разметка из присланной клиентом; null и пустая строка — как есть.
    /// </summary>
    /// <param name="keepImage">
    /// Остаётся ли рисунок с этим номером (связан с документом или читается правящим); без предиката остаются все
    /// рисунки с правильным адресом. Рисунок с чужим адресом снимается в любом случае.
    /// </param>
    public string? Sanitize(string? html, Func<Guid, bool>? keepImage = null) =>
        string.IsNullOrEmpty(html) ? html : Images(Tables(_sanitizer.Sanitize(StylesToTags(html))), keepImage).Trim();

    private static readonly HashSet<string> BlockTags =
    [
        "p", "br", "li", "tr", "td", "th", "div", "h1", "h2", "h3", "h4", "h5", "h6",
        "blockquote", "pre", "ul", "ol", "table", "thead", "tbody", "tfoot"
    ];

    /// <summary>
    /// Простой текст форматированного поля без разметки (пробелы сжаты, неразрывные пробелы — обычные).
    /// <paramref name="hasImage"/> — есть ли в разметке рисунок (<c>&lt;img&gt;</c>).
    /// </summary>
    public static string PlainText(string? html, out bool hasImage)
    {
        hasImage = false;
        if (string.IsNullOrWhiteSpace(html)) return "";
        var body = new HtmlParser().ParseDocument("").Body!;
        body.InnerHtml = html;
        var buffer = new System.Text.StringBuilder();
        var pendingSpace = false;
        Extract(body, ref hasImage, buffer, ref pendingSpace);
        return buffer.ToString().Trim();

        static void Extract(INode node, ref bool image, System.Text.StringBuilder sb, ref bool space)
        {
            foreach (var child in node.ChildNodes)
                switch (child)
                {
                    case IText text:
                        foreach (var ch in text.Data)
                            if (char.IsWhiteSpace(ch) || ch == '\u00A0')
                            {
                                if (sb.Length > 0) space = true;
                            }
                            else
                            {
                                if (space && sb.Length > 0) sb.Append(' ');
                                space = false;
                                sb.Append(ch);
                            }
                        break;
                    case IElement e when DroppedWithContent.Contains(e.LocalName):
                        break;
                    case IElement { LocalName: "img" }:
                        image = true;
                        break;
                    case IElement e:
                        var block = BlockTags.Contains(e.LocalName);
                        if (block && sb.Length > 0) space = true;
                        Extract(e, ref image, sb, ref space);
                        if (block && sb.Length > 0) space = true;
                        break;
                }
        }
    }

    public static string PlainText(string? html) => PlainText(html, out _);

    /// <summary>Пустой форматированный текст — без текста и рисунка (пустой абзац, пустая таблица, одни пробелы).</summary>
    public static bool IsEmpty(string? html) => PlainText(html, out var hasImage).Length == 0 && !hasImage;

    /// <summary>
    /// Рисунки после белого списка: адрес — только <c>/api/images/{номер}</c>, <c>width</c> и <c>height</c> — целые числа
    /// от 1 до <see cref="MaxImageSide"/>, <c>alt</c> — текст; иное снимается, а рисунок с чужим адресом, <c>data:</c>,
    /// <c>file:</c> или не из разрешённых — убирается целиком. У остальных элементов размеров нет.
    /// </summary>
    private static string Images(string html, Func<Guid, bool>? keep)
    {
        if (!html.Contains("<img", StringComparison.OrdinalIgnoreCase) && !html.Contains("width=", StringComparison.OrdinalIgnoreCase) &&
            !html.Contains("height=", StringComparison.OrdinalIgnoreCase))
            return html;
        var body = new HtmlParser().ParseDocument("").Body!;
        body.InnerHtml = html;

        foreach (var element in body.QuerySelectorAll("[width], [height], [src], [alt]").Where(e => e.LocalName != "img").ToList())
            foreach (var name in new[] { "width", "height", "src", "alt" }) element.RemoveAttribute(name);

        foreach (var image in body.QuerySelectorAll("img").ToList())
        {
            var source = image.GetAttribute("src")?.Trim() ?? "";
            if (!ImageAddress().IsMatch(source) || !Guid.TryParse(source["/api/images/".Length..], out var id) ||
                keep is not null && !keep(id))
            {
                image.Remove();
                continue;
            }
            foreach (var name in image.Attributes.Select(a => a.Name).Where(n => n is not ("src" or "width" or "height" or "alt")).ToList())
                image.RemoveAttribute(name);
            image.SetAttribute("src", DocumentImages.Address(id));
            foreach (var name in new[] { "width", "height" })
            {
                if (image.GetAttribute(name) is not { } value) continue;
                if (Digits5().IsMatch(value) && int.Parse(value) is var size and >= 1 and <= MaxImageSide)
                    image.SetAttribute(name, size.ToString());
                else image.RemoveAttribute(name);
            }
            // Описание — простой текст: угловые скобки в значении атрибута безвредны, но разметке в нём делать нечего.
            var alt = image.GetAttribute("alt")?.Replace("<", "").Replace(">", "").Trim();
            if (string.IsNullOrEmpty(alt)) image.RemoveAttribute("alt");
            else image.SetAttribute("alt", alt.Length > MaxAltLength ? alt[..MaxAltLength] : alt);
        }
        return body.InnerHtml;
    }

    /// <summary>
    /// Полужирный и курсив, заданные стилем, — в теги. Редактор Radzen (execCommand браузера) оформляет их
    /// <c>&lt;span style="font-weight: bold;"&gt;</c>; без перевода санитайзер снял бы span со стилем, и
    /// форматирование молча пропало бы. Стиль вне белого списка дальше всё равно снимается.
    /// </summary>
    private static string StylesToTags(string html)
    {
        if (!html.Contains("style", StringComparison.OrdinalIgnoreCase)) return html;
        var document = new HtmlParser().ParseDocument("");
        var body = document.Body!;
        body.InnerHtml = html;
        foreach (var element in body.QuerySelectorAll("[style]").ToList())
        {
            var style = element.GetAttribute("style") ?? "";
            if (BoldStyle().IsMatch(style)) Wrap(element, "strong");
            if (ItalicStyle().IsMatch(style)) Wrap(element, "em");
        }
        return body.InnerHtml;

        void Wrap(IElement element, string tag)
        {
            var wrapper = document.CreateElement(tag);
            while (element.FirstChild is { } child) wrapper.AppendChild(child);
            element.AppendChild(wrapper);
        }
    }

    /// <summary>
    /// Таблицы после белого списка: объединение ячеек — только у <c>td</c>/<c>th</c> и только числом от 2 до
    /// <see cref="MaxSpan"/> (иное — снимается: ячейка занимает одно место), вложенная таблица — текстом. Печать и
    /// редактор рассчитывают на одноуровневую таблицу; слова вложенной остаются в ячейке внешней.
    /// </summary>
    private static string Tables(string html)
    {
        if (!html.Contains("<t", StringComparison.OrdinalIgnoreCase) && !html.Contains("span=", StringComparison.OrdinalIgnoreCase))
            return html;
        var body = new HtmlParser().ParseDocument("").Body!;
        body.InnerHtml = html;

        // Сначала самые глубокие: у внешней таблицы к тому времени останутся только свои строки.
        var nested = body.QuerySelectorAll("td table, th table").ToList();
        for (var i = nested.Count - 1; i >= 0; i--) Flatten(nested[i]);

        foreach (var space in body.QuerySelectorAll("table, thead, tbody, tfoot, tr, td, th").SelectMany(e => e.ChildNodes)
                     .OfType<IText>().Where(IsLayoutSpace).ToList())
            space.Remove();

        foreach (var element in body.QuerySelectorAll("[colspan], [rowspan]").ToList())
            foreach (var name in SpanAttributes)
            {
                if (element.GetAttribute(name) is not { } value) continue;
                if (element.LocalName is "td" or "th" && Digits().IsMatch(value) &&
                    int.Parse(value) is var span && span is > 1 and <= MaxSpan)
                    element.SetAttribute(name, span.ToString());
                else element.RemoveAttribute(name);
            }
        return body.InnerHtml;
    }

    // Ячейки вложенной таблицы — подряд через пробел, строки и текст вокруг — через перенос: слова не склеиваются.
    private static void Flatten(IElement table)
    {
        var parent = table.ParentElement!;
        var owner = table.Owner!;
        if (Neighbor(table, previous: true) is { } before && before is not IElement { LocalName: "br" })
            parent.InsertBefore(owner.CreateElement("br"), table);
        var after = Neighbor(table, previous: false);

        var rows = table.QuerySelectorAll("tr").ToList();
        for (var r = 0; r < rows.Count; r++)
        {
            if (r > 0)
            {
                TrimTail();
                parent.InsertBefore(owner.CreateElement("br"), table);
            }
            var cells = rows[r].Children.Where(c => c.LocalName is "td" or "th").ToList();
            for (var c = 0; c < cells.Count; c++)
            {
                if (c > 0) Space();
                foreach (var child in cells[c].ChildNodes.ToList())
                    if (child is IElement { LocalName: "p" } paragraph)
                    {
                        // Абзац внутри абзаца не бывает: слова абзаца ячейки — просто текст строки.
                        while (paragraph.FirstChild is { } word) parent.InsertBefore(word, table);
                        Space();
                    }
                    else parent.InsertBefore(child, table);
            }
        }
        TrimTail();
        if (after is not null and not IElement { LocalName: "br" }) parent.InsertBefore(owner.CreateElement("br"), table);
        table.Remove();

        // Пробел не нужен, если слова уже разделены.
        void Space()
        {
            if (table.PreviousSibling is IText { Data: var text } && text.EndsWith(' ')) return;
            parent.InsertBefore(owner.CreateTextNode(" "), table);
        }

        // Пробел в конце строки — след разделителя, который не понадобился.
        void TrimTail()
        {
            if (table.PreviousSibling is IText { Data: var text } last && text.EndsWith(' ')) last.Data = text.TrimEnd();
        }
    }

    // Отступы и переводы строк между строками и ячейками, по краям ячейки и между её абзацами (так выглядит таблица
    // из Word) — не текст. Пробел между словами внутри ячейки остаётся, как и неразрывный пробел: редактор кладёт его
    // в пустую ячейку, чтобы в неё можно было встать курсором.
    private static bool IsLayoutSpace(IText text) =>
        text.Data.All(c => c is ' ' or '\t' or '\r' or '\n' or '\f') &&
        (text.ParentElement is { LocalName: "table" or "thead" or "tbody" or "tfoot" or "tr" } ||
         text.PreviousSibling is null or IElement { LocalName: "p" or "ul" or "ol" } ||
         text.NextSibling is null or IElement { LocalName: "p" or "ul" or "ol" });

    // Соседний с таблицей узел, не считая пустых строк между разметкой.
    private static INode? Neighbor(IElement table, bool previous)
    {
        var node = previous ? table.PreviousSibling : table.NextSibling;
        while (node is IText { Data: var text } && string.IsNullOrWhiteSpace(text))
            node = previous ? node.PreviousSibling : node.NextSibling;
        return node;
    }
}
