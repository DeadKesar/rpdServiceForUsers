using System.Text.Json.Nodes;
using RpdFos.Core.Documents;

namespace RpdFos.Web.Forms.Widgets;

internal static class FosAssignments
{
    public static IEnumerable<JsonObject> Rows(JsonObject payload) =>
        ((payload["passport"] as JsonObject)?["sections"] as JsonArray ?? []).OfType<JsonObject>();

    public static int Number(JsonObject row) =>
        int.TryParse(row["section_number"]?.ToString(), out var n) ? n : 0;

    public static string Label(JsonObject row) => $"{Number(row)}. {row["section_title"]}";

    // За один проход по строкам собираем подписи для всех заданий банка.
    public static ILookup<FosDistribution.TaskKey, int> ByTask(JsonObject payload) =>
        Rows(payload).Where(row => Number(row) > 0)
            .SelectMany(row => FosDistribution.Expand(payload, row["tasks"] as JsonArray ?? []).Tasks,
                (row, task) => (task, section: Number(row)))
            .Distinct().OrderBy(x => x.section).ToLookup(x => x.task, x => x.section);
}
