using System.Text.Json.Nodes;
using RpdFos.Core.Documents;
using Xunit;

namespace RpdFos.Api.Tests.Documents;

public class FosDistributionTests
{
    private static JsonObject Document() => JsonNode.Parse("""
        {
          "linked_rpd":{"sections":[{"number":1},{"number":2,"title":"Тема","competence_codes":["К-1"]}]},
          "task_bank":[
            {"group":"A","section_number":2,"tasks":[{"number":1},{"number":2},{"number":3},{"number":5}]},
            {"group":"B","section_number":2,"tasks":[{"number":1}]},
            {"group":"C","section_number":8,"tasks":[{"number":7}]}
          ],
          "passport":{
            "sections":[{"section_number":1,"tasks":[{"group":"A","from":1,"to":3},{"group":"A","from":2}]}],
            "indicators":[{"indicator_code":"И-1","tasks":[{"group":"A"}]}]
          }
        }
        """)!.AsObject();

    private static JsonArray Links(JsonObject doc, string table = "sections") =>
        doc["passport"]![table]![0]!["tasks"]!.AsArray();

    [Fact]
    public void Expansion_deduplicates_pairs_and_reports_broken_references_even_for_partial_matches()
    {
        var doc = Document();
        var links = Links(doc);
        links.Add(JsonNode.Parse("""{"group":"B","to":1}"""));
        links.Add(JsonNode.Parse("""{"group":"A","from":3,"to":5}"""));
        links.Add(JsonNode.Parse("""{"group":"X"}"""));
        links.Add(JsonNode.Parse("""{"group":"A","from":4}"""));
        var selected = FosDistribution.Expand(doc, links);
        Assert.Equal(5, selected.Tasks.Count);
        Assert.Contains(new("B", 1), selected.Tasks);
        Assert.Equal(links.Skip(3), selected.Invalid);
        Assert.False(FosDistribution.IsComplete(1, int.MaxValue, [1, 2]));
        Assert.False(FosDistribution.IsComplete(2, 1, [1, 2]));
    }

    [Fact]
    public void All_tracks_new_tasks_while_collapsed_ranges_stay_fixed()
    {
        var doc = Document();
        var ranges = new JsonArray(FosDistribution.Collapse("A", [5, 2, 1, 2, 3]).ToArray());
        Assert.Equal(2, ranges.Count);
        doc["task_bank"]![0]!["tasks"]!.AsArray().Add(new JsonObject { ["number"] = 6 });
        Assert.Equal(4, FosDistribution.Expand(doc, ranges).Tasks.Count);
        Assert.Equal(5, FosDistribution.Expand(doc, Links(doc, "indicators")).Tasks.Count);
    }

    [Fact]
    public void Deletion_splits_ranges_freezes_all_and_does_not_restore_links_on_reuse()
    {
        var doc = Document();
        var warning = FosDistribution.RemovalWarning(doc, "A", 2);
        Assert.Contains("раздел 1", warning);
        Assert.Contains("И-1", warning);
        Assert.Contains("фиксированным", warning);
        FosDistribution.RemoveLinks(doc, "A", 2);
        var tasks = doc["task_bank"]![0]!["tasks"]!.AsArray();
        tasks.RemoveAt(1);
        tasks.Add(new JsonObject { ["number"] = 2 });
        Assert.Equal(2, Links(doc).Count);
        Assert.Equal(3, Links(doc, "indicators").Count);
        foreach (var table in new[] { "sections", "indicators" })
        {
            var selected = FosDistribution.Expand(doc, Links(doc, table));
            Assert.Empty(selected.Invalid);
            Assert.DoesNotContain(new("A", 2), selected.Tasks);
        }
        FosDistribution.RemoveLinks(doc, "A");
        Assert.Empty(Links(doc));
        Assert.Empty(Links(doc, "indicators"));
    }

    [Fact]
    public void Rename_and_renumber_preserve_single_tasks_in_both_tables()
    {
        var doc = Document();
        Links(doc).Add(JsonNode.Parse("""{"group":"A","to":5}"""));
        Links(doc, "indicators")[0]!["from"] = 5;
        Assert.False(FosDistribution.Rename(doc, "A", "B"));
        Assert.True(FosDistribution.Rename(doc, "A", "D"));
        Assert.Null(FosBank.Renumber(doc, "D").Problem);
        Assert.Equal([1], FosDistribution.SectionsFor(doc, new("D", 4)));
        Assert.Equal(new FosDistribution.TaskKey("D", 4),
            Assert.Single(FosDistribution.Expand(doc, Links(doc, "indicators")).Tasks));
    }

    [Fact]
    public void Preview_is_read_only_and_transfer_prefers_existing_links_then_snapshot_and_preserves_manual_rows()
    {
        var doc = Document();
        var before = doc.DeepClone();
        var preview = FosDistribution.Preview(doc);
        Assert.True(JsonNode.DeepEquals(before, doc));
        Assert.Equal([5], preview[0].Unassigned);
        Assert.True(preview[1].AssignAll);
        Assert.Equal([7], preview[2].Unassigned);
        Assert.True(FosDistribution.Migrate(doc));
        Assert.True(JsonNode.DeepEquals(before["passport"]!["indicators"], doc["passport"]!["indicators"]));
        Assert.Equal([1], FosDistribution.SectionsFor(doc, new("A", 1)));
        Assert.Empty(FosDistribution.SectionsFor(doc, new("A", 5)));
        Assert.Equal([2], FosDistribution.SectionsFor(doc, new("B", 1)));
        Assert.Empty(FosDistribution.SectionsFor(doc, new("C", 7)));
        var second = doc["passport"]!["sections"]![1]!;
        Assert.Equal("К-1", (string?)second["competence_codes"]![0]);
        second["tasks"]!.AsArray().Add(new JsonObject { ["group"] = "A" });
        Assert.Equal([1, 2], FosDistribution.SectionsFor(doc, new("A", 1)).Order());
        var after = doc.DeepClone();
        Assert.False(FosDistribution.Migrate(doc));
        Assert.True(JsonNode.DeepEquals(after, doc));
    }
}
