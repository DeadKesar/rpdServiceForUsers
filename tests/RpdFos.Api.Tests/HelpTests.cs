using System.Net;
using System.Reflection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using RpdFos.Api.Features.Help;
using RpdFos.Web.Help;
using Xunit;

namespace RpdFos.Api.Tests;

/// <summary>
/// Встроенная справка (этап 8, B12; FR-HLP-02): у каждой страницы клиента и хоста есть раздел, и его якорь есть на странице
/// /help/…, которую отдаёт хост. База для справки не нужна.
/// </summary>
public sealed class HelpTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private static readonly string?[] Roles = [null, "teacher", "methodist", "approver", "admin"];

    private HttpClient Client() => factory.WithWebHostBuilder(b => b.UseEnvironment("Testing"))
        .CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    [Fact]
    public async Task Missing_manual_is_404_even_when_its_name_is_in_the_help_map()
    {
        var missingFolder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        using var host = factory.WithWebHostBuilder(b => b.UseEnvironment("Testing")
            .ConfigureServices(services => services.AddSingleton(new HelpPages(missingFolder))));
        using var client = host.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/help/teacher")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/help/unknown")).StatusCode);
    }

    // Страницы клиента — по @page компонентов, страницы хоста — по маршрутам Razor Pages.
    private List<string> AppRoutes()
    {
        var client = typeof(HelpMap).Assembly.GetTypes()
            .SelectMany(t => t.GetCustomAttributes<Microsoft.AspNetCore.Components.RouteAttribute>())
            .Select(r => r.Template);
        var host = factory.WithWebHostBuilder(b => b.UseEnvironment("Testing")).Services
            .GetRequiredService<IActionDescriptorCollectionProvider>().ActionDescriptors.Items
            .OfType<PageActionDescriptor>().Select(p => p.ViewEnginePath);
        return client.Concat(host).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToList();
    }

    // Пример адреса по шаблону: параметр Guid — пустым Guid, остальные — словом.
    private static string Sample(string route) => string.Join('/', route.Split('/').Select(s =>
        s.StartsWith('{') ? s.Contains(":guid") ? Guid.Empty.ToString() : "login" : s));

    [Fact]
    public void Every_page_of_the_app_is_in_the_map_and_the_map_has_no_other_pages()
    {
        var routes = AppRoutes();
        Assert.Contains("/documents/{Id:guid}", routes);
        Assert.Contains("/Account/Login", routes);
        Assert.Equal(routes, HelpMap.Routes.Order(StringComparer.Ordinal), StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Every_section_of_the_map_has_its_anchor_in_the_served_pages()
    {
        var client = Client();
        var pages = new Dictionary<string, string>();
        foreach (var manual in HelpMap.Manuals) pages[manual] = await client.GetStringAsync($"/help/{manual}");

        var missing = AppRoutes()
            .SelectMany(route => HelpMap.SectionsOf(route)
                .Concat(Roles.Select(role => HelpMap.For(Sample(route), r => r == role)))
                .Where(s => !pages.TryGetValue(s.Manual, out var html) || !html.Contains($"id=\"{s.Anchor}\""))
                .Select(s => $"{route} → {s.Url}"))
            .Distinct().ToList();
        Assert.Empty(missing);
        Assert.Contains($"id=\"{HelpMap.Default.Anchor}\"", pages[HelpMap.Default.Manual]);
    }

    [Theory]
    [InlineData("/", null, "/help/teacher#purpose")]
    [InlineData("", "admin", "/help/sysadmin#admin")]
    [InlineData("documents", "teacher", "/help/teacher#documents-list")]
    [InlineData("documents/new?type=fos", "teacher", "/help/teacher#create")]
    [InlineData("documents/104e75ae-0000-0000-0000-000000000000", "teacher", "/help/teacher#editor")]
    [InlineData("documents/104e75ae-0000-0000-0000-000000000000", "methodist", "/help/methodist#review-document")]
    [InlineData("documents/104e75ae-0000-0000-0000-000000000000", "approver", "/help/teacher#approver-read")]
    [InlineData("documents/104e75ae-0000-0000-0000-000000000000", "admin", "/help/sysadmin#admin-status")]
    [InlineData("documents/not-a-guid", "teacher", "/help/teacher#purpose")]   // такой страницы нет
    [InlineData("templates", "teacher", "/help/teacher#roles")]
    [InlineData("templates", "methodist", "/help/methodist#templates-list")]
    [InlineData("directory", "methodist", "/help/methodist#employees")]
    [InlineData("directory", "admin", "/help/sysadmin#admin-employees")]
    [InlineData("users", "admin", "/help/sysadmin#admin-users")]
    [InlineData("/account/login?ReturnUrl=%2Fconnect", null, "/help/teacher#login")] // регистр и запрос не мешают
    public void Section_depends_on_page_and_role(string path, string? role, string url) =>
        Assert.Equal(url, HelpMap.For(path, r => r == role).Url);

    [Fact]
    public void Methodist_who_is_also_a_teacher_gets_the_review_section_of_a_document() =>
        Assert.Equal("/help/methodist#review-document",
            HelpMap.For($"documents/{Guid.Empty}", r => r is "teacher" or "methodist").Url);

    [Fact]
    public async Task Help_page_has_numbered_sections_figures_and_links_to_other_manuals()
    {
        var client = Client();
        var methodist = await client.GetAsync("/help/methodist");
        Assert.Equal(HttpStatusCode.OK, methodist.StatusCode);
        Assert.Equal("text/html", methodist.Content.Headers.ContentType?.MediaType);
        var html = await methodist.Content.ReadAsStringAsync();

        Assert.Contains("<h1>Руководство методиста", html);
        Assert.Contains("<a href=\"#import\">", html);            // оглавление
        Assert.Contains("href=\"teacher#approver\"", html);       // ссылка на другое руководство — на его страницу
        Assert.DoesNotContain(".md#", html);
        Assert.Contains("<figcaption>Рисунок 1 — ", html);

        var image = await client.GetAsync("/help/img/methodist-imports.png");
        Assert.Equal(HttpStatusCode.OK, image.StatusCode);
        Assert.Equal("image/png", image.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Help_index_lists_every_manual_without_sign_in()
    {
        var html = await Client().GetStringAsync("/help");
        foreach (var manual in HelpMap.Manuals) Assert.Contains($"href=\"/help/{manual}\"", html);
    }

    [Theory]
    [InlineData("/help/readme")]
    [InlineData("/help/img/nope.png")]
    [InlineData("/help/img/..%2Fteacher.md")]
    [InlineData("/help/img/teacher.md")]
    public async Task Unknown_help_files_are_not_served(string url) =>
        Assert.Equal(HttpStatusCode.NotFound, (await Client().GetAsync(url)).StatusCode);

    [Fact]
    public async Task Sign_in_page_has_help_button()
    {
        var html = await Client().GetStringAsync("/Account/ForgotPassword");
        Assert.Contains("href=\"/help/teacher#forgot-password\"", html);
    }
}
