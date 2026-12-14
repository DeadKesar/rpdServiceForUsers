using RpdFos.Web.Models;
using RpdFos.Web.Pages;
using Xunit;

namespace RpdFos.Api.Tests.Client;

public class TemplateSearchTests
{
    [Fact]
    public void SearchMatchesNameOrPlanAndClearsWithoutLosingOptions()
    {
        var plan = new PlanItem(Guid.NewGuid(), "09.03.01", "Информатика", "Системы", 2026, "очная", 1);
        var first = new TemplateItem(Guid.NewGuid(), "rpd", "РПД", "Общий", "published", "", 1, 1,
            Guid.NewGuid(), null, default, null);
        var second = first with { Id = Guid.NewGuid(), Name = "Базовый", Plan = plan };
        List<TemplateItem> items = [first, second];

        Assert.Equal(first, Assert.Single(DocumentNew.FilterTemplates(items, " ОБЩ ")));
        Assert.Equal(second, Assert.Single(DocumentNew.FilterTemplates(items, "информ")));
        Assert.Empty(DocumentNew.FilterTemplates(items, "2025"));
        Assert.Equal([first, second], DocumentNew.FilterTemplates(items, " "));
    }
}
