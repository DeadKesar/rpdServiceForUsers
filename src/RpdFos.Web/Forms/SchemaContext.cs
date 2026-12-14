using System.Text.Json;
using System.Text.Json.Nodes;
using RpdFos.Web.Models;

namespace RpdFos.Web.Forms;

/// <summary>
/// Общее для полей формы документа: схема из шаблона, редактируемое содержимое, метаданные (поля только для чтения,
/// скрытые планом места, кандидаты в компетенции) и уведомления о правках — от них зависят автосохранение
/// и подтверждение ухода со страницы.
/// </summary>
public sealed class SchemaContext(JsonElement root, JsonObject payload, DocumentMetadata metadata, Action changed, Action edited)
{
    public JsonElement Root { get; } = root;
    public JsonObject Payload { get; } = payload;
    // У ранних шаблонов отдельного перечня практических занятий нет.
    public bool HasPracticeTopics => Root.TryGetProperty("properties", out var properties) &&
        properties.TryGetProperty("thematic_plan", out _) && properties.TryGetProperty("practical_classes", out _);

    /// <summary>Метаданные; после исправления трудоёмкости редактор подменяет скрытые места из ответа сохранения.</summary>
    public DocumentMetadata Metadata { get; set; } = metadata;

    /// <summary>Документ целиком только для чтения: статус не позволяет правку или пользователь — не автор.</summary>
    public bool Locked { get; set; }

    /// <summary>
    /// Значения по умолчанию шаблона — стандартные пункты для подсказок (виды самостоятельной работы). На странице
    /// шаблона это само редактируемое содержимое.
    /// </summary>
    public JsonObject? Defaults { get; set; }

    /// <summary>
    /// Форма значений по умолчанию на странице шаблона: часть полей имеет смысл только в документе (разделы
    /// тематического плана, часы по семестрам) — виджеты их не показывают.
    /// </summary>
    public bool IsTemplate { get; set; }

    /// <summary>
    /// Документ, содержимое которого правится: в него загружаются рисунки форматированного текста (этап 7, B4а). У значений по
    /// умолчанию шаблона документа нет — рисунков там нет.
    /// </summary>
    public Guid? DocumentId { get; set; }

    /// <summary>Замечания к документу — методиста и согласующих — показываются у полей.</summary>
    public List<CommentItem> Comments { get; set; } = [];

    /// <summary>Замечания к полям оставляют методист на проверке и согласующий до своей отметки (этап 7, A2).</summary>
    public bool CanComment { get; set; }

    /// <summary>Автор на доработке отмечает замечания разрешёнными.</summary>
    public bool CanResolve { get; set; }

    /// <summary>Добавить замечание к полю (место, текст); false — не добавлено, причину покажет страница.</summary>
    public Func<string, string, Task<bool>>? AddComment { get; set; }

    /// <summary>
    /// Свои замечания снимают методист на проверке (этап 6, A2) и согласующий до своей отметки (этап 7, A2): свои — по
    /// записи справочника <see cref="ViewerId"/>.
    /// </summary>
    public bool CanResolveOwn { get; set; }

    /// <summary>Методист на проверке снимает и замечания, оставленные на согласовании (этап 7, A2).</summary>
    public bool CanResolveApproval { get; set; }

    public Guid? ViewerId { get; set; }

    /// <summary>Можно ли отметить замечание разрешённым: автор — любое, методист — своё и согласующих, согласующий — своё.</summary>
    public bool CanResolveComment(CommentItem c) =>
        !c.IsResolved && (CanResolve || CanResolveOwn && c.AuthorId == ViewerId || CanResolveApproval && c.FromApproval);

    public Func<CommentItem, Task>? ResolveComment { get; set; }

    /// <summary>
    /// «Перенумеровать» группу банка заданий ФОС (этап 7, B5): страница сохраняет открытый раздел и просит сервер сделать
    /// нумерацию сплошной вместе со ссылками паспорта. Нет у значений по умолчанию шаблона и у документа, который не правится.
    /// </summary>
    public Func<string, Task>? RenumberBank { get; set; }

    /// <summary>
    /// «Предложить» оценочные средства ФОС (этап 7, B6): по индикаторам, у которых средство уже есть, сервер подбирает типовые
    /// средства остальным. Ничего не сохраняет — строки добавляет виджет, в несохранённую форму. null — недоступно.
    /// </summary>
    public Func<string[], Task<MeansSuggestionResult?>>? SuggestMeans { get; set; }

    /// <summary>Окно подтверждения действия в виджете (текст, заголовок, опасное действие).</summary>
    public Func<string, string?, bool, Task<bool>>? Confirm { get; set; }

    /// <summary>
    /// Замечания к самому месту, а для <paramref name="subtree"/> — и к вложенным в него полям. Замечания к удалённым записям
    /// у полей не показываются: их номер мог занять другая запись — они в списке замечаний документа (этап 8, A14).
    /// </summary>
    public IEnumerable<CommentItem> CommentsAt(string path, bool subtree) =>
        Comments.Where(c => !c.IsRecordDeleted &&
            (c.FieldPath == path || subtree && c.FieldPath.StartsWith(path + "/", StringComparison.Ordinal)));

    /// <summary>id элемента поля на странице — для перехода к полю из списка замечаний и ошибок.</summary>
    public static string Anchor(string path) => "field" + path.Replace('/', '-');

    /// <summary>Правка завершена (уход из поля, кнопка, флажок): форма перерисовывается целиком — итоги, заполненность.</summary>
    public void Changed()
    {
        changed();
        SectionCheckRequested?.Invoke();
    }

    /// <summary>
    /// Правка завершена в поле <paramref name="path"/>. Исправление поля из плана сохраняется сразу
    /// (<see cref="PlanFieldChanged"/>): пометка, предупреждения проверки и история обновляются без перезагрузки.
    /// </summary>
    public void Changed(string path)
    {
        changed();
        if (CorrectPlan && IsPlanPath(path)) PlanFieldChanged?.Invoke();
        else SectionCheckRequested?.Invoke();
    }

    /// <summary>
    /// Правка поля завершена — редактор проверяет раздел без сохранения (этап 5.2, B4.1): рамки и индикаторы
    /// обновляются сразу, а не при автосохранении.
    /// </summary>
    public Action? SectionCheckRequested { get; set; }

    /// <summary>Ввод в поле <paramref name="path"/>; у поля из плана форма перерисовывается — пометка видна при наборе.</summary>
    public void Edited(string path)
    {
        edited();
        if (CorrectPlan && IsPlanPath(path)) changed();
    }

    /// <summary>Исправлено поле из плана — редактор сохраняет раздел сразу.</summary>
    public Action? PlanFieldChanged { get; set; }

    private bool IsPlanPath(string path) =>
        Metadata.PlanValues is { } values && values.Keys.Any(p => path == p || path.StartsWith(p + "/", StringComparison.Ordinal));

    /// <summary>
    /// Ввод в поле, из которого пользователь ещё не ушёл (oninput): правка сразу отмечается несохранённой — иначе
    /// закрытие вкладки или переход на другой сайт не спросили бы подтверждения. Форма на каждую клавишу не перерисовывается.
    /// </summary>
    public void Edited() => edited();

    /// <summary>Пользователь исправляет поля из учебного плана: методист на проверке и после приёма, администратор (этап 5.1).</summary>
    public bool CorrectPlan { get; set; }

    /// <summary>Исправления полей из плана — кто, когда, было, стало.</summary>
    public List<PlanCorrection> Corrections { get; set; } = [];

    // Поле из плана открыто только исправляющему; остальное — по статусу: само место или вложенное в закрытое место.
    public bool IsReadOnly(string path, JsonElement schema)
    {
        // Производное поле (вид курсового проектирования) следует за видами аттестации и руками не правится (этап 5.2).
        if (IsDerived(schema)) return true;
        if (IsPlanField(path, schema)) return !CorrectPlan;
        return Locked || Metadata.ReadOnlyPaths.Any(p => path == p || path.StartsWith(p + "/", StringComparison.Ordinal));
    }

    private static bool IsDerived(JsonElement schema) =>
        schema.ValueKind == JsonValueKind.Object && Text(schema, "x-source") == "parser.discipline.course_work_kind";

    private bool IsPlanField(string path, JsonElement schema) =>
        schema.ValueKind == JsonValueKind.Object && schema.TryGetProperty("readOnly", out var r) && r.ValueKind == JsonValueKind.True ||
        Metadata.PlanValues is { } values && values.Keys.Any(p => path == p || path.StartsWith(p + "/", StringComparison.Ordinal));

    /// <summary>
    /// Пометка исправленного поля из плана: «изменено методистом, в плане: 24»; значение как в плане — null. В печати
    /// пометок нет. Коды перечислений — названиями из <paramref name="enumSchema"/> (виды аттестации — «Экзамен»).
    /// </summary>
    public string? PlanMark(string path, JsonNode? current, JsonElement enumSchema = default)
    {
        if (PlanValueAt(path) is not var (found, plan) || !found) return null;
        if (JsonNode.DeepEquals(Normalize(plan), Normalize(current))) return null;
        return $"изменено методистом, в плане: {PlanText(plan, enumSchema)}";
    }

    /// <summary>Кто и когда последним исправлял это место — для подсказки у пометки.</summary>
    public string? CorrectionInfo(string path) =>
        Corrections.LastOrDefault(c => c.Path == path || c.Path.StartsWith(path + "/", StringComparison.Ordinal)) is { } c
            ? $"{c.ChangedBy ?? "—"}, {c.ChangedAt.ToLocalTime():dd.MM.yyyy HH:mm}"
            : null;

    // Значение по плану на месте path: поле плана целиком или его часть («семестр 1 → лекции»).
    private (bool Found, JsonNode? Value)? PlanValueAt(string path)
    {
        if (Metadata.PlanValues is not { } values) return null;
        var root = values.Keys.FirstOrDefault(p => path == p || path.StartsWith(p + "/", StringComparison.Ordinal));
        if (root is null) return null;
        JsonNode? node = values[root] is { } v ? JsonNode.Parse(v.GetRawText()) : null;
        foreach (var segment in path[root.Length..].Split('/', StringSplitOptions.RemoveEmptyEntries))
            node = node switch
            {
                JsonObject o => o[segment],
                JsonArray a when int.TryParse(segment, out var i) && i < a.Count => a[i],
                _ => null
            };
        return (true, node);
    }

    // Число из формы и из сервера хранятся по-разному — сравнение через текст JSON.
    private static JsonNode? Normalize(JsonNode? node) => node is null ? null : JsonNode.Parse(node.ToJsonString());

    public static string PlanText(JsonNode? value, JsonElement enumSchema = default) => value switch
    {
        null => "—",
        JsonArray a => a.Count == 0 ? "—" : string.Join(", ", a.Select(x => PlanText(x, enumSchema))),
        JsonValue v when v.TryGetValue(out string? s) => s.Length == 0 ? "—" : EnumTitle(enumSchema, s),
        _ => value.ToJsonString()
    };

    /// <summary>
    /// Поле из учебного плана — для пометки источника: закрыто схемой (<c>readOnly</c>). Предзаполненные, но
    /// редактируемые поля (учебный год) пометки не получают — их меняет автор.
    /// </summary>
    public bool FromPlan(string path, JsonElement schema) =>
        schema.TryGetProperty("readOnly", out var r) && r.ValueKind == JsonValueKind.True ||
        Metadata.ReadOnlyPaths.Any(p => path == p || path.StartsWith(p + "/", StringComparison.Ordinal));

    public bool IsHidden(string path) => Metadata.HiddenPaths.Contains(path);

    /// <summary>
    /// Ошибка полной проверки у самого поля — из <c>Missing</c> его раздела (этап 5.2): рамка и подпись под полем.
    /// Незаполненное обязательное — «Обязательное поле», остальное — текстом ошибки. Ошибок нет — null.
    /// </summary>
    public string? MissingAt(string path)
    {
        var segments = path.TrimStart('/').Split('/');
        var errors = Metadata.Sections.FirstOrDefault(s => s.Key == segments[0])?.Missing ?? [];
        var error = errors.FirstOrDefault(m => m.Path == path);
        if (error is not null) return IsRequired(error) ? "Обязательное поле" : error.Message;

        // Объекта ещё нет в содержимом (раздел не начат) — проверка называет пустым его самого; рамку получают его
        // обязательные поля, где автор и будет их заполнять.
        if (segments.Length < 2) return null;
        var parent = "/" + string.Join('/', segments[..^1]);
        return errors.Any(m => m.Path == parent && IsRequired(m)) && SchemaAt(parent) is { } schema &&
               schema.TryGetProperty("required", out var required) && required.ValueKind == JsonValueKind.Array &&
               required.EnumerateArray().Any(r => r.GetString() == segments[^1])
            ? "Обязательное поле"
            : null;

        static bool IsRequired(FieldError e) => e.Message.StartsWith("Обязательное поле", StringComparison.Ordinal);
    }

    /// <summary>
    /// Раздел верхнего уровня с ошибкой «обязательное поле» — это не начатый раздел: рамки у его полей, не у раздела.
    /// </summary>
    public bool FramesChildren(string path) =>
        path.Count(c => c == '/') == 1 && SchemaAt(path) is { } s && Type(s) == "object" &&
        Metadata.Sections.FirstOrDefault(x => "/" + x.Key == path)?.Missing.Any(m => m.Path == path &&
            m.Message.StartsWith("Обязательное поле", StringComparison.Ordinal)) == true;

    // Подсхема места: свойства объектов и элементы списков, с переходом по $ref.
    private JsonElement? SchemaAt(string path)
    {
        var node = Root;
        foreach (var raw in path.TrimStart('/').Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (int.TryParse(raw, out _) && node.TryGetProperty("items", out var items)) node = Resolve(items);
            else if (node.TryGetProperty("properties", out var props) && props.TryGetProperty(raw, out var next)) node = Resolve(next);
            else return null;
        }
        return node;
    }

    /// <summary>Переход по локальным ссылкам схемы «#/$defs/…».</summary>
    public JsonElement Resolve(JsonElement node)
    {
        for (var depth = 0; depth < 16 && node.ValueKind == JsonValueKind.Object && node.TryGetProperty("$ref", out var reference); depth++)
        {
            var value = reference.GetString() ?? "";
            if (!value.StartsWith("#/")) break;
            var target = Root;
            foreach (var segment in value[2..].Split('/'))
                if (!target.TryGetProperty(segment, out target)) return node;
            node = target;
        }
        return node;
    }

    /// <summary>
    /// Подпись места в содержимом для пользователя: «Протокол заседания кафедры → Дата заседания», элементы
    /// списков — по номеру. Первый сегмент — раздел: он и так виден в заголовке.
    /// </summary>
    public string FieldTitle(string path)
    {
        var node = Root;
        var titles = new List<string>();
        foreach (var raw in path.TrimStart('/').Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (int.TryParse(raw, out var index) && node.ValueKind == JsonValueKind.Object && node.TryGetProperty("items", out var items))
            {
                node = Resolve(items);
                titles.Add($"№ {index + 1}");
            }
            else if (node.ValueKind == JsonValueKind.Object && node.TryGetProperty("properties", out var props) &&
                     props.TryGetProperty(raw, out var next))
            {
                node = Resolve(next);
                titles.Add(Text(node, "title") ?? raw);
            }
            else
            {
                // Связь с темой есть и в документах по старым схемам без подписи этого поля.
                titles.Add(raw == "topic_id" && path.StartsWith("/practical_classes/", StringComparison.Ordinal)
                    ? "Тема плана (3.1)" : raw);
                break;
            }
        }
        return titles.Count > 1 ? string.Join(" → ", titles.Skip(1)) : titles.FirstOrDefault() ?? path;
    }

    public static string? Text(JsonElement schema, string name) =>
        schema.ValueKind == JsonValueKind.Object && schema.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;

    public static string Type(JsonElement schema) => Text(schema, "type") ?? "string";

    /// <summary>Подпись значения перечисления: <c>x-enum-titles</c> схемы или сам код.</summary>
    public static string EnumTitle(JsonElement schema, string value) =>
        schema.ValueKind == JsonValueKind.Object && schema.TryGetProperty("x-enum-titles", out var titles) &&
        titles.TryGetProperty(value, out var title)
            ? title.GetString() ?? value
            : value;
}
