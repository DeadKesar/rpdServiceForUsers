using Carter;

namespace RpdFos.Api.Features.Help;

/// <summary>
/// Срез «Справка» (этап 8, B12; FR-HLP-02, NFR-SUP-09): руководства страницами /help/… для кнопки «?». Без входа: справка нужна
/// и на странице входа, а в руководствах нет ничего, кроме того, что лежит в репозитории.
/// </summary>
public class HelpModule : ICarterModule
{
    public void AddRoutes(IEndpointRouteBuilder app)
    {
        var help = app.MapGroup("/help").AllowAnonymous().ExcludeFromDescription();

        help.MapGet("/", (HelpPages pages) => Results.Content(pages.Index(), "text/html; charset=utf-8"));

        help.MapGet("/{manual}", (string manual, HelpPages pages) =>
            pages.Page(manual) is { } page ? Results.Content(page, "text/html; charset=utf-8") : Results.NotFound());

        help.MapGet("/img/{file}", (string file, HelpPages pages) =>
            pages.Image(file) is { } path ? Results.File(path, "image/png") : Results.NotFound());
    }
}
