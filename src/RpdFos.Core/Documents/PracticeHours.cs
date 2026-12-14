using System.Text.Json.Nodes;

namespace RpdFos.Core.Documents;

/// <summary>Общая для редактора, проверки и печати связь практических занятий с темами РПД.</summary>
internal static class PracticeHours
{
    // У старых тем ключа нет. До первого сохранения обе стороны вычисляют один и тот же ключ.
    public static string TopicId(JsonObject topic, int index) => Id(topic) ?? $"legacy-{index}";

    private static string? Id(JsonObject row) =>
        row["topic_id"] is JsonValue v && v.TryGetValue<string>(out var id) && !string.IsNullOrWhiteSpace(id) ? id : null;

    public static int? Number(JsonObject row, string key) =>
        row[key] is JsonValue v && v.TryGetValue<int>(out var n) ? n : null;

    public static int? Resolve(JsonArray topics, JsonObject lesson)
    {
        var id = Id(lesson);
        var section = Number(lesson, "section_number");
        int? found = null;
        for (var i = 0; i < topics.Count; i++)
        {
            if (topics[i] is not JsonObject topic) continue;
            // Если выбранная тема удалена, не переносим занятие на другую тему того же раздела.
            if (id is not null ? TopicId(topic, i) != id : section is null || Number(topic, "section_number") != section)
                continue;
            if (found is not null) return null;
            found = i;
        }
        return found;
    }

    public static int[] Calculate(JsonArray topics, JsonArray? lessons, bool bind = false)
    {
        var hours = new int[topics.Count];
        if (lessons is not null)
            foreach (var lesson in lessons.OfType<JsonObject>())
                if (Resolve(topics, lesson) is { } i && topics[i] is JsonObject topic)
                {
                    hours[i] += Number(lesson, "hours") ?? 0;
                    if (!bind) continue;
                    lesson["topic_id"] = TopicId(topic, i);
                    if (Number(topic, "section_number") is { } section) lesson["section_number"] = section;
                    else lesson.Remove("section_number");
                }
        return hours;
    }

    public static void Apply(JsonObject payload)
    {
        if (payload["thematic_plan"] is not JsonArray topics) return;
        var lessons = payload["practical_classes"] as JsonArray;
        var hours = Calculate(topics, lessons, bind: true);
        for (var i = 0; i < topics.Count; i++)
        {
            if (topics[i] is not JsonObject topic) continue;
            topic["topic_id"] = TopicId(topic, i);
            topic["hours"] ??= new JsonObject();
            if (topic["hours"] is JsonObject values) values["practice"] = hours[i];
        }
    }
}
