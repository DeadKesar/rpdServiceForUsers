using System.Text.Json.Nodes;
using RpdFos.Core.Documents;
using Xunit;

namespace RpdFos.Api.Tests.Documents;

public class PracticeHoursTests
{
    [Fact]
    public void Saving_legacy_classes_links_them_to_the_topic_and_follows_its_section_change()
    {
        var payload = JsonNode.Parse("""
            { "thematic_plan": [
                { "section_number": 1, "hours": { "lectures": 4, "practice": 7 } },
                { "section_number": 2, "hours": { "practice": 7 } } ],
              "practical_classes": [
                { "section_number": 1, "hours": 2 },
                { "section_number": 1, "hours": 4 },
                { "section_number": 2, "hours": 8 } ] }
            """)!.AsObject();
        var topics = payload["thematic_plan"]!.AsArray();
        var lessons = payload["practical_classes"]!.AsArray();

        PracticeHours.Apply(payload);

        Assert.Equal([6, 8], topics.Select(t => (int)t!["hours"]!["practice"]!));
        Assert.Equal(4, (int)topics[0]!["hours"]!["lectures"]!);
        var id = (string)topics[0]!["topic_id"]!;
        Assert.False(string.IsNullOrWhiteSpace(id));
        Assert.Equal(id, (string?)lessons[0]!["topic_id"]);
        Assert.Equal(id, (string?)lessons[1]!["topic_id"]);

        // В одном разделе теперь две темы. Перенос и удаление занятия не должны менять часы соседней темы.
        topics[0]!["section_number"] = 2;
        lessons.RemoveAt(0);
        PracticeHours.Apply(payload);

        Assert.Equal(2, (int)lessons[0]!["section_number"]!);
        Assert.Equal(id, (string?)lessons[0]!["topic_id"]);
        Assert.Equal([4, 8], topics.Select(t => (int)t!["hours"]!["practice"]!));

        // После удаления выбранной темы занятие не переходит автоматически к оставшейся.
        topics.RemoveAt(0);
        PracticeHours.Apply(payload);
        Assert.Equal(8, (int)topics[0]!["hours"]!["practice"]!);

        lessons.Clear();
        PracticeHours.Apply(payload);
        Assert.Equal(0, (int)topics[0]!["hours"]!["practice"]!);
    }
}
