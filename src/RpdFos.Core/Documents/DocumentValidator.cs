using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using RpdFos.Core.DocumentTypes;
using CompiledSchema = Corvus.Text.Json.Validator.JsonSchema;
using ResultsCollector = Corvus.Text.Json.JsonSchemaResultsCollector;
using ResultsLevel = Corvus.Text.Json.JsonSchemaResultsLevel;

namespace RpdFos.Core.Documents;

/// <summary>
/// Режим проверки. Черновик сохраняется незаполненным: обязательность и полнота (required, minLength, minItems)
/// не проверяются, ошибки типов и форматов блокируют сохранение. Отправка — полная проверка с обязательными
/// полями и <c>x-required-for-status</c>.
/// </summary>
public enum ValidationMode { Draft, Submit }

/// <summary>
/// Замечание проверки содержимого: место (JSON Pointer поля), сообщение для пользователя и уровень. Ошибка
/// блокирует отправку; предупреждение показывается автору и методисту, но отправку не блокирует. <paramref name="Rule"/> —
/// имя правила (<c>x-validation-rule</c>), если замечание его: по нему редактор ФОС собирает панель «Сквозная проверка».
/// </summary>
public sealed record DocumentValidationError(string Path, string Message, string Level = IssueLevels.Error, string? Rule = null);

public static class IssueLevels
{
    public const string Error = "error", Warning = "warning";
}

/// <summary>Проверка содержимого документа по JSON Schema его шаблона (FR-VAL-01).</summary>
public interface IDocumentValidator
{
    /// <param name="schemaJson">Снимок схемы из шаблона документа.</param>
    /// <param name="payload">Содержимое документа.</param>
    /// <param name="mode">Черновик или отправка.</param>
    /// <param name="targetStatus">Статус, в который переходит документ, — для <c>x-required-for-status</c>.</param>
    IReadOnlyList<DocumentValidationError> Validate(string schemaJson, JsonElement payload, ValidationMode mode,
        string targetStatus = DocumentStatuses.UnderReview);
}

/// <summary>
/// Валидатор на Corvus.Text.Json.Validator (Draft 2020-12, Apache 2.0). x-расширения схем — аннотации,
/// валидатор их пропускает. Схема компилируется один раз на текст снимка; ссылки на схемы других типов
/// (ФОС → РПД) разрешает реестр типов — ни файловой системы, ни сети.
/// </summary>
public sealed class DocumentValidator(DocumentTypeRegistry registry) : IDocumentValidator
{
    // Полнота заполнения: в черновике не проверяется.
    private static readonly HashSet<string> Completeness = ["required", "minLength", "minItems", "minProperties"];

    private readonly ConcurrentDictionary<string, CompiledSchema> _compiled = new();

    /// <summary>
    /// Ключевые слова-утверждения, о которых валидатор сообщает пользователю. Остальные отказы — обёртки
    /// применителей (properties, items, $ref: «подсхема не прошла») — повторяют отказ вложенного поля.
    /// </summary>
    public static readonly IReadOnlySet<string> Assertions = new HashSet<string>
    {
        "type", "enum", "const", "pattern", "format", "minimum", "maximum", "exclusiveMinimum", "exclusiveMaximum",
        "multipleOf", "minLength", "maxLength", "minItems", "maxItems", "uniqueItems", "required", "minProperties",
        "maxProperties", "additionalProperties", "dependentRequired"
    };

    public IReadOnlyList<DocumentValidationError> Validate(string schemaJson, JsonElement payload, ValidationMode mode,
        string targetStatus = DocumentStatuses.UnderReview)
    {
        var schema = JsonDocument.Parse(schemaJson).RootElement;
        var normalized = NormalizeForValidation(schema, payload);
        var errors = new List<DocumentValidationError>();

        using (var collector = ResultsCollector.Create(ResultsLevel.Detailed))
        {
            Compile(schemaJson).Validate(normalized.GetRawText(), collector);
            foreach (var result in collector.EnumerateResults())
            {
                if (result.IsMatch) continue;
                var location = result.GetSchemaEvaluationLocationText();
                var keyword = location[(location.LastIndexOf('/') + 1)..];
                if (!Assertions.Contains(keyword) || mode == ValidationMode.Draft && Completeness.Contains(keyword))
                    continue;
                // Место — поле; у required — само недостающее поле, а не объект, где его нет.
                var path = result.GetDocumentEvaluationLocationText();
                errors.Add(new DocumentValidationError(path, Message(keyword, SchemaInspector.SubschemaAt(schema, path, registry.FindSchema))));
            }
        }

        if (mode == ValidationMode.Submit)
            errors.AddRange(RequiredForStatus(schema, normalized, targetStatus));

        return errors.Distinct().OrderBy(e => e.Path, StringComparer.Ordinal).ToList();
    }

    // При проверке форматированный текст заменяется простым текстом без разметки, а пустые форматированные поля и пустые
    // записи методических указаний приравниваются к отсутствующим: обязательность и minLength проверяются по содержимому,
    // рисунок без текста считается заполненным для обязательности (NFR-SEC-04, FR-DOC-03).
    private JsonElement NormalizeForValidation(JsonElement schema, JsonElement payload)
    {
        if (payload.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array)) return payload;
        var node = JsonNode.Parse(payload.GetRawText());
        if (node is null) return payload;
        var root = schema;
        var top = SchemaInspector.Deref(schema, ref root, registry.FindSchema) ?? schema;
        if (!Walk(node, top, root, 0)) return payload;
        return JsonDocument.Parse(node.ToJsonString()).RootElement;

        bool Walk(JsonNode current, JsonElement nodeSchema, JsonElement currentRoot, int depth)
        {
            if (depth > 16) return false;
            var changed = false;
            if (current is JsonObject o && nodeSchema.TryGetProperty("properties", out var props) && props.ValueKind == JsonValueKind.Object)
            {
                foreach (var key in o.Select(kv => kv.Key).ToList())
                {
                    if (o[key] is not { } child || !props.TryGetProperty(key, out var rawProp)) continue;
                    var childRoot = currentRoot;
                    var childSchema = SchemaInspector.Deref(rawProp, ref childRoot, registry.FindSchema);
                    if (childSchema is null) continue;
                    if (IsWidget(rawProp, "richtext") || IsWidget(childSchema.Value, "richtext"))
                    {
                        if (child is JsonValue v && v.TryGetValue(out string? html))
                        {
                            var plain = RichTextSanitizer.PlainText(html, out var hasImage);
                            if (plain.Length == 0 && !hasImage) o.Remove(key);
                            else o[key] = JsonValue.Create(plain);
                            changed = true;
                        }
                    }
                    else if ((IsWidget(rawProp, "guideline") || IsWidget(childSchema.Value, "guideline")) &&
                             child is JsonObject g && IsEmptyGuideline(g))
                    {
                        o.Remove(key);
                        changed = true;
                    }
                    else
                    {
                        changed |= Walk(child, childSchema.Value, childRoot, depth + 1);
                    }
                }
            }
            else if (current is JsonArray a && nodeSchema.TryGetProperty("items", out var rawItems))
            {
                var itemsRoot = currentRoot;
                var itemSchema = SchemaInspector.Deref(rawItems, ref itemsRoot, registry.FindSchema);
                if (itemSchema is null) return changed;
                var richItem = IsWidget(rawItems, "richtext") || IsWidget(itemSchema.Value, "richtext");
                for (var i = 0; i < a.Count; i++)
                {
                    if (a[i] is not { } item) continue;
                    if (richItem)
                    {
                        if (item is JsonValue v && v.TryGetValue(out string? html))
                        {
                            a[i] = JsonValue.Create(RichTextSanitizer.PlainText(html, out _));
                            changed = true;
                        }
                    }
                    else
                    {
                        changed |= Walk(item, itemSchema.Value, itemsRoot, depth + 1);
                    }
                }
            }
            return changed;
        }
    }

    internal static bool IsEmptyGuideline(JsonObject g) =>
        g.All(kv => kv.Key is "text" or "url" &&
            (kv.Value is null || kv.Value is JsonValue v && v.TryGetValue(out string? s) && string.IsNullOrWhiteSpace(s)));

    private static bool IsWidget(JsonElement schema, string name) =>
        schema.ValueKind == JsonValueKind.Object && schema.TryGetProperty("x-ui-widget", out var w) &&
        w.ValueKind == JsonValueKind.String && w.GetString() == name;

    // Поле обязательно при переходе в указанный статус и дальше по пути к утверждению.
    private IEnumerable<DocumentValidationError> RequiredForStatus(JsonElement schema, JsonElement payload, string targetStatus)
    {
        foreach (var (pattern, status) in SchemaInspector.RequiredForStatus(schema, registry.FindSchema))
        {
            if (DocumentStatuses.Progress(targetStatus) < Math.Max(1, DocumentStatuses.Progress(status))) continue;
            foreach (var path in Missing(payload, pattern.TrimStart('/').Split('/'), ""))
                yield return new DocumentValidationError(path,
                    $"Обязательно для перехода в статус «{DocumentStatuses.Title(status)}»");
        }
    }

    // Места по шаблону пути, где поля нет. Нет родителя — молчим: его отсутствие уже ошибка required выше.
    private static IEnumerable<string> Missing(JsonElement node, string[] segments, string path)
    {
        if (segments.Length == 0) yield break;
        var segment = segments[0];
        if (segment == "*")
        {
            if (node.ValueKind != JsonValueKind.Array) yield break;
            var i = 0;
            foreach (var item in node.EnumerateArray())
                foreach (var missing in Missing(item, segments[1..], $"{path}/{i++}"))
                    yield return missing;
            yield break;
        }
        if (node.ValueKind != JsonValueKind.Object) yield break;
        var name = segment.Replace("~1", "/").Replace("~0", "~");
        var present = node.TryGetProperty(name, out var child) && child.ValueKind != JsonValueKind.Null;
        if (segments.Length == 1)
        {
            if (!present) yield return $"{path}/{segment}";
            yield break;
        }
        if (present)
            foreach (var missing in Missing(child, segments[1..], $"{path}/{segment}"))
                yield return missing;
    }

    private static string Message(string keyword, JsonElement? field)
    {
        string? Value(string name) => field is { ValueKind: JsonValueKind.Object } f && f.TryGetProperty(name, out var v)
            ? v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText()
            : null;

        return keyword switch
        {
            "required" => "Обязательное поле не заполнено",
            "type" => $"Ожидается {TypeTitle(field)}",
            "enum" or "const" => "Значение не из списка допустимых",
            "pattern" => Value("description") is { } hint ? $"Неверный формат. {hint}" : "Неверный формат",
            "format" => Value("format") switch
            {
                "date" => "Ожидается дата в формате ГГГГ-ММ-ДД",
                "uri" => "Ожидается адрес ссылки, например https://…",
                "email" => "Ожидается адрес электронной почты",
                "uuid" => "Ожидается запись справочника — выберите её из списка",
                var format => $"Неверный формат ({format})"
            },
            "minimum" => $"Значение должно быть не меньше {Value("minimum")}",
            "maximum" => $"Значение должно быть не больше {Value("maximum")}",
            "exclusiveMinimum" => $"Значение должно быть больше {Value("exclusiveMinimum")}",
            "exclusiveMaximum" => $"Значение должно быть меньше {Value("exclusiveMaximum")}",
            "multipleOf" => $"Значение должно быть кратно {Value("multipleOf")}",
            "minLength" => $"Слишком короткий текст: нужно не меньше {Count(Value("minLength"), "символа", "символов", "символов")}",
            "maxLength" => $"Слишком длинный текст: допустимо не больше {Count(Value("maxLength"), "символа", "символов", "символов")}",
            "minItems" => Value("minItems") == "1" ? "Добавьте хотя бы один элемент"
                : $"Нужно не меньше {Count(Value("minItems"), "элемента", "элементов", "элементов")}",
            "maxItems" => $"Допустимо не больше {Count(Value("maxItems"), "элемента", "элементов", "элементов")}",
            "uniqueItems" => "Элементы списка повторяются",
            "additionalProperties" => "Поле не предусмотрено структурой документа",
            "minProperties" or "dependentRequired" => "Раздел заполнен не полностью",
            "maxProperties" => "В разделе слишком много полей",
            _ => "Значение не соответствует структуре документа"
        };
    }

    // «не меньше 1 символа», «2 символов», «50 символов»: после «не меньше / не больше» — родительный падеж.
    private static string Count(string? value, string one, string few, string many)
    {
        if (!int.TryParse(value, out var n)) return $"{value} {many}";
        var word = n % 10 == 1 && n % 100 != 11 ? one : n % 10 is >= 2 and <= 4 && n % 100 is < 12 or > 14 ? few : many;
        return $"{n} {word}";
    }

    private static string TypeTitle(JsonElement? field)
    {
        var type = field is { ValueKind: JsonValueKind.Object } f && f.TryGetProperty("type", out var t)
            ? t.ValueKind == JsonValueKind.Array ? t.EnumerateArray().FirstOrDefault().GetString() : t.GetString()
            : null;
        return type switch
        {
            "string" => "текст",
            "integer" => "целое число",
            "number" => "число",
            "boolean" => "«да» или «нет»",
            "array" => "список",
            "object" => "раздел с полями",
            _ => "значение другого вида"
        };
    }

    private CompiledSchema Compile(string schemaJson) =>
        _compiled.GetOrAdd(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(schemaJson))), _ =>
            // Corvus кэширует схемы по $id; у снимков разных шаблонов $id один, поэтому кэш обновляется,
            // а скомпилированная схема хранится здесь — по содержимому снимка.
            CompiledSchema.FromText(schemaJson, null, Options, refreshCache: true));

    private CompiledSchema.Options Options => new(
        allowFileSystemAndHttpResolution: false,
        alwaysAssertFormat: true,
        additionalDocumentResolver: Resolve);

    // Схема другого типа по $id (ФОС ссылается на титул и лист согласования РПД).
    private bool Resolve(string uri, out ReadOnlyMemory<byte> utf8Json)
    {
        var type = registry.All.FirstOrDefault(t => t.SchemaId == uri);
        utf8Json = type is null ? default : Encoding.UTF8.GetBytes(type.SchemaJson);
        return type is not null;
    }
}
