using System.Text.Json.Nodes;
using RpdFos.Core.Documents;
using Xunit;
using static RpdFos.Core.Documents.FosIndicators;

namespace RpdFos.Api.Tests.Documents;

public class FosIndicatorsTests
{
    private static JsonObject Sample()
    {
        var doc = JsonNode.Parse("""
            {
              "linked_rpd":{
                "competences":[{"code":"К","indicators":[{"code":"И1"},{"code":"И2"}]}],
                "sections":[
                  {"number":1,"title":"А","indicator_codes":["И1","И2"]},
                  {"number":2,"title":"Б","indicator_codes":["И2"]},
                  {"number":3,"title":"В","indicator_codes":["И1"]},
                  {"number":4,"title":"Г","competence_codes":["К"]}
                ]
              },
              "task_bank":[{"group":"Т","kind":"tests","tasks":[
                {"number":1,"indicator_codes":["И2"]},{"number":2},{"number":4,"indicator_codes":["И1"]}
              ]}],
              "passport":{"sections":[
                {"section_number":1,"tasks":[{"group":"Т"},{"group":"Т","from":1}]},
                {"section_number":2,"tasks":[{"group":"Т"}]}
              ]}
            }
            """)!.AsObject();
        FosPassportRows.Prepare(doc);
        return doc;
    }

    private static JsonObject Line(JsonObject doc, int i) => doc["passport"]!["indicators"]![i]!.AsObject();
    private static JsonArray Bank(JsonObject doc) => doc["task_bank"]![0]!["tasks"]!.AsArray();
    private static Pair Test(int section, int n) => new(section, new("Т", n));

    [Fact]
    public void Intersection_preserves_section_identity_and_pending_choices_are_not_counted()
    {
        var doc = Sample();
        var result = Calculate(doc);
        Assert.Equal([1, 3], result.Numbers("И1"));
        Assert.Equal([1, 2], result.Numbers("И2"));
        Assert.Equal([Test(2, 4)], result.Conflicts);
        Assert.Equal(["И1", "И2"], result.Choices.Where(c => c.Pending).Select(c => c.Code));
        Assert.Equal([Test(1, 1), Test(2, 1), Test(2, 2)],
            result.Choices.Where(c => c.Included && c.Code == "И2").Select(c => c.Pair));
        Assert.Equal(4, Line(doc, 0)["tasks"]![0]!["from"]!.GetValue<int>());
        Assert.Equal(2, Line(doc, 1)["tasks"]![0]!["to"]!.GetValue<int>());
    }

    [Fact]
    public void Decisions_survive_reopening_and_all_includes_new_tasks()
    {
        var doc = Sample();
        Decide(Line(doc, 0), Test(1, 2), false);
        Decide(Line(doc, 1), Test(1, 2), true);
        Apply(doc);
        var saved = doc.ToJsonString();
        doc = JsonNode.Parse(saved)!.AsObject();
        Apply(doc);
        Assert.Equal(saved, doc.ToJsonString());
        Bank(doc).Add(new JsonObject { ["number"] = 5 });
        Apply(doc);
        var choices = Calculate(doc).Choices;
        Assert.DoesNotContain(choices, c => c.Pair == Test(1, 2) && c.Code == "И1" && c.Included);
        Assert.Contains(choices, c => c.Pair == Test(1, 2) && c.Code == "И2" && c.Included);
        Assert.Equal(2, choices.Count(c => c.Pending && c.Pair == Test(1, 5)));
        Assert.Contains(choices, c => c.Included && c.Pair == Test(2, 5));
        Reset(Line(doc, 0));
        Assert.Single(Calculate(doc).Choices, c => c.Pending && c.Pair == Test(1, 2));
    }

    [Fact]
    public void Old_manual_row_is_unchanged_until_accepted()
    {
        var doc = Sample();
        var row = Line(doc, 0);
        row.Remove("mode");
        row["tasks"] = new JsonArray(new JsonObject { ["group"] = "Т" });
        var before = row.ToJsonString();
        FosPassportRows.Prepare(doc);
        Assert.Equal(before, row.ToJsonString());
        Reset(row);
        Apply(doc);
        Assert.Equal(4, row["tasks"]![0]!["from"]!.GetValue<int>());
    }

    [Fact]
    public void Section_selection_applies_only_without_plan_codes_and_requires_snapshot_indicators()
    {
        var doc = Sample();
        var row = doc["passport"]!["sections"]![3]!;
        row["selected_indicators"] = new JsonArray("И1");
        row["tasks"] = new JsonArray(new JsonObject { ["group"] = "Т", ["from"] = 2 });
        Assert.Contains(Calculate(doc).Choices, c => c.Pair == Test(4, 2) && c.Included && c.Code == "И1");
        doc["linked_rpd"]!["competences"] = new JsonArray();
        Apply(doc);
        Assert.Empty(Calculate(doc).Choices);
        Assert.Single(Calculate(doc).Sections.Single(s => s.Number == 4).Obsolete);
        Assert.Null(row["selected_indicators"]);
        Assert.Empty(Line(doc, 0)["tasks"]!.AsArray());
    }

    [Fact]
    public void Preview_does_not_assign_and_explicit_addition_respects_marks()
    {
        var doc = Sample();
        var before = doc.ToJsonString();
        Assert.Contains(Test(3, 2), Additions(doc, Calculate(doc), "И1"));
        Assert.False(AddWithSection(doc, Line(doc, 0), Test(3, 1)));
        Assert.Equal(before, doc.ToJsonString());
        Assert.True(AddWithSection(doc, Line(doc, 0), Test(3, 2)));
        Assert.Contains(3, FosDistribution.SectionsFor(doc, new("Т", 2)));
        Assert.Contains(Calculate(doc).Choices, c => c.Pair == Test(3, 2) && c.Included);
        Assert.Empty(Edits(doc));
    }

    [Theory]
    [InlineData("questions")]
    [InlineData("tasks")]
    public void Repeated_numbers_are_merged_per_group_and_decisions_are_section_specific(string kind)
    {
        var doc = Sample();
        doc["task_bank"]![0]!["kind"] = kind;
        var other = doc["task_bank"]![0]!.DeepClone();
        other["group"] = "Д";
        doc["task_bank"]!.AsArray().Add(other);
        doc["passport"]!["sections"]![1]!["tasks"]!.AsArray().Add(new JsonObject { ["group"] = "Д", ["from"] = 1 });
        Apply(doc);
        var refs = Line(doc, 1)["tasks"]!.AsArray();
        Assert.Equal(2, refs.Count);
        Assert.Equal(3, FosDistribution.Expand(doc, refs).Tasks.Count);
        Decide(Line(doc, 1), Test(1, 1), false);
        Apply(doc);
        Assert.Equal(3, FosDistribution.Expand(doc, Line(doc, 1)["tasks"]!.AsArray()).Tasks.Count);
        Bank(doc)[0]!["indicator_codes"] = new JsonArray("И1");
        Apply(doc);
        Assert.Single(Calculate(doc).Stale);
    }

    [Fact]
    public void Renumber_and_rename_follow_the_task_but_reuse_does_not_restore_old_decisions()
    {
        var doc = Sample();
        Decide(Line(doc, 0), Test(1, 4), false);
        Assert.Null(FosBank.Renumber(doc, "Т").Problem);
        Assert.True(FosDistribution.Rename(doc, "Т", "Н"));
        Assert.Contains(Calculate(doc).Choices, c => c.Pair == new Pair(1, new("Н", 3)) && c.Decision == false);
        FosDistribution.RemoveLinks(doc, "Н", 3);
        Bank(doc).RemoveAt(2);
        Bank(doc).Add(new JsonObject { ["number"] = 3 });
        doc["passport"]!["sections"]![0]!["tasks"] = new JsonArray(new JsonObject { ["group"] = "Н" });
        Apply(doc);
        Assert.Single(Calculate(doc).Stale);
        Assert.Contains(Calculate(doc).Choices, c => c.Pair.Task.Number == 3 && c.Code == "И1" && c.Pending);
    }
}
