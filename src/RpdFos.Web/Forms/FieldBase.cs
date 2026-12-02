using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Components;

namespace RpdFos.Web.Forms;

/// <summary>
/// Поле формы документа: значение — узел содержимого в контейнере <see cref="Parent"/> под ключом <see cref="Key"/>
/// (имя свойства объекта или номер элемента списка), <see cref="Schema"/> — его подсхема. Так устроены и
/// универсальный обработчик, и виджеты из реестра — новый виджет получает те же параметры.
/// </summary>
public abstract class FieldBase : ComponentBase
{
    [Parameter, EditorRequired] public SchemaContext Context { get; set; } = default!;
    [Parameter, EditorRequired] public JsonElement Schema { get; set; }
    [Parameter, EditorRequired] public JsonNode Parent { get; set; } = default!;
    [Parameter, EditorRequired] public string Key { get; set; } = "";
    [Parameter, EditorRequired] public string Path { get; set; } = "";
    [Parameter] public string? Label { get; set; }

    /// <summary>
    /// Прикрепить контейнер к содержимому перед первой правкой. Пустой раздел-объект не добавляется в содержимое
    /// заранее: пустой «Протокол заседания кафедры» уже считался бы начатым и требовал реквизитов.
    /// </summary>
    [Parameter] public Action? EnsureParent { get; set; }

    /// <summary>Открепить пустой вложенный объект от родителя, когда из него удалено последнее значение.</summary>
    [Parameter] public Action? DetachIfEmpty { get; set; }

    protected JsonNode? Value => Parent switch
    {
        JsonObject o => o[Key],
        JsonArray a when int.TryParse(Key, out var i) && i < a.Count => a[i],
        _ => null
    };

    protected void SetValue(JsonNode? value)
    {
        Assign(value);
        Context.Changed(Path);
    }

    /// <summary>
    /// Значение по мере ввода (oninput) — сразу в содержимое: автосохранение во время набора сохранит то, что на экране.
    /// </summary>
    protected void InputValue(JsonNode? value)
    {
        Assign(value);
        Context.Edited(Path);
    }

    private void Assign(JsonNode? value)
    {
        if (value is null && Parent is JsonObject existing)
        {
            existing.Remove(Key);
            if (existing.Count == 0) DetachIfEmpty?.Invoke();
            return;
        }
        EnsureParent?.Invoke();
        switch (Parent)
        {
            case JsonObject o when value is null: o.Remove(Key); break;
            case JsonObject o: o[Key] = value; break;
            // Пустой элемент списка — пустая строка, а не null: у вопроса билета (форматированный текст) схема ждёт строку.
            case JsonArray a when int.TryParse(Key, out var i) && i < a.Count: a[i] = value ?? JsonValue.Create(""); break;
        }
    }

    /// <summary>
    /// Начало текста поля для свёрнутой строки списка: разметка снята, пробелы сжаты, длинное усечено. Рисунок без слов
    /// называется «рисунок», таблица — «таблица».
    /// </summary>
    protected static string Preview(JsonNode? html, int length = 140)
    {
        var raw = html is JsonValue v && v.TryGetValue(out string? s) ? s : "";
        var text = System.Text.RegularExpressions.Regex.Replace(
            System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(raw, "<[^>]*>|&nbsp;", " ")), @"\s+", " ").Trim();
        if (text.Length == 0)
            return System.Text.RegularExpressions.Regex.IsMatch(raw, "<img", System.Text.RegularExpressions.RegexOptions.IgnoreCase) ? "рисунок"
                : System.Text.RegularExpressions.Regex.IsMatch(raw, "<table", System.Text.RegularExpressions.RegexOptions.IgnoreCase) ? "таблица" : "";
        return text.Length <= length ? text : text[..length].TrimEnd() + "…";
    }

    protected bool ReadOnly => Context.IsReadOnly(Path, Schema);
    protected bool FromPlan => Context.FromPlan(Path, Schema);
    protected string Title => Label ?? SchemaContext.Text(Schema, "title") ?? SchemaContext.Text(Schema, "description") ?? Key;

    /// <summary>Пояснение под полем, если оно не совпадает с подписью.</summary>
    protected string? Hint => SchemaContext.Text(Schema, "description") is { } d && d != Title ? d : null;

    protected string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue(out string? s) ? s : node?.ToString();

    /// <summary>
    /// Целое из содержимого. Значение, пришедшее с сервера, и созданное в клиенте хранятся по-разному
    /// (JsonElement и примитив .NET): чтение через текст одинаково для обоих.
    /// </summary>
    protected static int Number(JsonNode? node) =>
        node is JsonValue && int.TryParse(node.ToString(), System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out var i) ? i : 0;

    /// <summary>Список в содержимом — существующий или новый, привязанный к месту поля.</summary>
    protected JsonArray EnsureArray()
    {
        if (Value is JsonArray existing) return existing;
        var created = new JsonArray();
        SetValue(created);
        return created;
    }

    protected JsonElement Items => Context.Resolve(Schema.TryGetProperty("items", out var items) ? items : default);
}
