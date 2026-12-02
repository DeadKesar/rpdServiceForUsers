using System.Text.Json;
using RpdFos.Core.DocumentTypes;

namespace RpdFos.Core.Documents;

/// <summary>
/// Полная проверка документа к отправке: схема шаблона в режиме отправки, условные разделы по трудоёмкости документа
/// и именованные правила (<c>x-validation-rule</c>). Видимый условный раздел (лабораторные, практические, курсовой
/// проект) обязателен — хотя бы одна запись; скрытый не проверяется: в печатной форме вместо него стандартная
/// заглушка. Результат — ошибки и предупреждения; отправку блокируют только ошибки.
/// </summary>
public static class DocumentSubmission
{
    public const string EmptyVisibleSection = "Раздел предусмотрен распределением часов — добавьте хотя бы одну запись";

    public static bool HasErrors(IEnumerable<DocumentValidationError> issues) => issues.Any(i => i.Level == IssueLevels.Error);

    public static IReadOnlyList<DocumentValidationError> Check(string schemaJson, JsonElement payload, DisciplineFacts facts,
        IDocumentValidator validator, ValidationRuleSet rules, Func<string, JsonElement?> resolve,
        string targetStatus = DocumentStatuses.UnderReview)
    {
        var schema = JsonDocument.Parse(schemaJson).RootElement;
        var hidden = new HashSet<string>();
        var semesters = DocumentSemesters.Of(payload, facts);
        var errors = new List<DocumentValidationError>();

        if (schema.TryGetProperty("properties", out var properties))
            foreach (var p in properties.EnumerateObject())
            {
                var root = schema;
                if (SchemaInspector.Deref(p.Value, ref root, resolve) is not { ValueKind: JsonValueKind.Object } section ||
                    !section.TryGetProperty("x-visible-if", out _))
                    continue;
                if (!ConditionalSections.IsVisible(section, semesters)) hidden.Add(p.Name);
                else if (!payload.TryGetProperty(p.Name, out var value) || IsEmpty(value, section, root, resolve))
                    errors.Add(new DocumentValidationError($"/{p.Name}", EmptyVisibleSection));
            }

        errors.AddRange(validator.Validate(schemaJson, payload, ValidationMode.Submit, targetStatus)
            .Where(e => !hidden.Contains(Section(e.Path))));
        errors.AddRange(rules.Run(schema, payload, facts, resolve, hidden));
        // Поле из плана исправлено методистом — предупреждение: отправку и приём оно не блокирует (этап 5.1).
        errors.AddRange(PlanFields.Differences(schema, payload, facts, resolve)
            .Where(d => !hidden.Contains(Section(d.Path)))
            .Select(d => new DocumentValidationError(d.Path,
                $"{PlanFields.DiffersFromPlan}: в плане {PlanFields.Text(d.PlanValue, SchemaInspector.SubschemaAt(schema, d.Path, resolve))}",
                IssueLevels.Warning)));
        return errors.Distinct().OrderBy(e => e.Path, StringComparer.Ordinal).ToList();
    }

    /// <summary>Раздел (первый сегмент пути) ошибки.</summary>
    public static string Section(string path) => path.TrimStart('/').Split('/')[0];

    // Запись — элемент списка или заполненное поле раздела-объекта; у форматированного текста пустотой считается
    // отсутствие текста и рисунков (пустые абзацы, пустая таблица, пробелы).
    public static bool IsEmpty(JsonElement value) => IsEmpty(value, null, null, null);

    public static bool IsEmpty(JsonElement value, JsonElement? schema, JsonElement? root, Func<string, JsonElement?>? resolve)
    {
        if (schema is { ValueKind: JsonValueKind.Object } s && s.TryGetProperty("x-ui-widget", out var widget) &&
            widget.ValueKind == JsonValueKind.String && widget.GetString() == "richtext" && value.ValueKind == JsonValueKind.String)
            return RichTextSanitizer.IsEmpty(value.GetString());

        return value.ValueKind switch
        {
            JsonValueKind.Array => value.GetArrayLength() == 0,
            JsonValueKind.Object => IsObjectEmpty(value, schema, root, resolve),
            JsonValueKind.String => string.IsNullOrWhiteSpace(value.GetString()),
            _ => value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
        };
    }

    private static bool IsObjectEmpty(JsonElement value, JsonElement? schema, JsonElement? root, Func<string, JsonElement?>? resolve)
    {
        var props = schema is { ValueKind: JsonValueKind.Object } s && s.TryGetProperty("properties", out var p) &&
                    p.ValueKind == JsonValueKind.Object
            ? p
            : (JsonElement?)null;
        foreach (var item in value.EnumerateObject())
        {
            JsonElement? childSchema = null;
            var childRoot = root;
            if (props is { } ps && ps.TryGetProperty(item.Name, out var raw))
            {
                if (resolve is not null && childRoot is { } r)
                {
                    childSchema = SchemaInspector.Deref(raw, ref r, resolve);
                    childRoot = r;
                }
                else childSchema = raw;
            }
            if (!IsEmpty(item.Value, childSchema, childRoot, resolve)) return false;
        }
        return true;
    }
}
