using System.Text.RegularExpressions;
using Xunit;

namespace RpdFos.Api.Tests;

/// <summary>
/// Трассировка требований (этап 8.1, A1): каждое FR и NFR проекта — ровно одной строкой docs/traceability.md
/// со статусом из списка, каждый сценарий UC-01…UC-10 — строкой второй таблицы.
/// Новое требование в главе 2 без строки трассировки роняет тест.
/// </summary>
public sealed partial class TraceabilityTests
{
    private static readonly string[] Statuses =
    [
        "сделано", "сделано иначе", "частично", "нет — перспектива по решению", "нет — решения нет", "сверх проекта", "замер — A3",
    ];

    private static readonly string RootDir = Root();

    private static string Root()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "RpdFos.slnx")))
            dir = Path.GetDirectoryName(dir);
        return dir ?? throw new InvalidOperationException("Корень репозитория не найден.");
    }

    [GeneratedRegex(@"\b(?:FR|NFR)-[A-Z]+-\d+\b")]
    private static partial Regex RequirementId();

    // Строка таблицы: | идентификатор | контур | статус | …
    [GeneratedRegex(@"^\|\s*((?:FR|NFR)-[A-Z]+-\d+)\s*\|[^|]*\|\s*([^|]*?)\s*\|")]
    private static partial Regex RequirementRow();

    [GeneratedRegex(@"^\|\s*(UC-\d+)\s*\|")]
    private static partial Regex ScenarioRow();

    private static string[] Traceability() => File.ReadAllLines(Path.Combine(RootDir, "docs", "traceability.md"));

    [Fact]
    public void Every_requirement_of_the_project_has_exactly_one_row_with_a_known_status()
    {
        var project = RequirementId()
            .Matches(File.ReadAllText(Path.Combine(RootDir, "docs", "design", "ВКР_2_Требования.md")))
            .Select(m => m.Value)
            .ToHashSet();
        Assert.NotEmpty(project);

        var rows = Traceability().Select(l => RequirementRow().Match(l)).Where(m => m.Success).ToList();

        Assert.Empty(project.Where(id => rows.Count(r => r.Groups[1].Value == id) != 1).Order());
        Assert.DoesNotContain(rows.Select(r => r.Groups[1].Value), id => !project.Contains(id));
        Assert.Empty(rows.Where(r => !Statuses.Contains(r.Groups[2].Value)).Select(r => $"{r.Groups[1].Value}: «{r.Groups[2].Value}»"));
    }

    [Fact]
    public void Every_use_case_has_exactly_one_row()
    {
        var rows = Traceability().Select(l => ScenarioRow().Match(l)).Where(m => m.Success).Select(m => m.Groups[1].Value).ToList();
        var expected = Enumerable.Range(1, 10).Select(n => $"UC-{n:00}").ToList();

        Assert.Equal(expected, rows);
    }
}
