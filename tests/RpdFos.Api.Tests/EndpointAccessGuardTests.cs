using System.Net;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using RpdFos.Api.Infrastructure;
using Xunit;

namespace RpdFos.Api.Tests;

/// <summary>
/// Охранный тест доступа (этап 8.1, A2, NFR-SEC-06): у каждой конечной точки хоста — политика доступа либо место в явном
/// перечне открытых. Новая точка без политики роняет тест, пока её не защитят или не впишут в перечень с причиной.
/// Хост — настоящий: схемы OpenIddict и cookie входа не подменяются, поэтому проверяется и ответ анонимному запросу.
/// База не нужна: без токена запрос не доходит до обработчика.
/// </summary>
public class EndpointAccessGuardTests(WebApplicationFactory<Program> factory)
    : IClassFixture<WebApplicationFactory<Program>>
{
    /// <summary>
    /// Открытые точки: «метод маршрут» → почему без входа. У страниц Razor метода нет — «*».
    /// Панель /hangfire в окружении Testing не подключена; её политику проверяет JobsTests.
    /// </summary>
    private static readonly Dictionary<string, string> Open = new()
    {
        ["GET,POST /connect/authorize"] = "OIDC: вход, проверку делает сам обработчик",
        ["POST /connect/token"] = "OIDC: обмен кода и обновление токена",
        ["GET,POST /connect/logout"] = "OIDC: выход",
        ["* /Account/Login"] = "страница входа",
        ["* /Account/AccessDenied"] = "страница «Нет доступа»",
        ["* /Account/ForgotPassword"] = "запрос ссылки восстановления пароля",
        ["* /Account/SetPassword"] = "новый пароль по ссылке из письма",
        ["* /Account/ConfirmEmail"] = "подтверждение нового адреса по ссылке из письма",
        ["* /Account/ChangePassword"] = "смена временного пароля при входе: вход проверяет сама страница",
        ["GET /health"] = "проверка живости для docker и nginx",
        ["GET /help/"] = "справка открыта без входа (решение автора, этап 8, B12)",
        ["GET /help/{manual}"] = "справка",
        ["GET /help/img/{file}"] = "рисунки справки",
        ["GET,HEAD /{*path:nonfile}"] = "файлы клиента: index.html для адресов клиента"
    };

    private IServiceProvider Host() =>
        factory.WithWebHostBuilder(b => b.UseEnvironment("Testing")).Services;

    private static List<RouteEndpoint> Endpoints(IServiceProvider services) =>
        services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();

    private static string Key(RouteEndpoint e)
    {
        var methods = e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods;
        var method = methods is { Count: > 0 } ? string.Join(",", methods.Order()) : "*";
        return method + " /" + e.RoutePattern.RawText!.TrimStart('/');
    }

    // Политика — атрибут/RequireAuthorization или готовая политика; AllowAnonymous снимает любую из них.
    private static bool IsProtected(Endpoint e) =>
        e.Metadata.GetMetadata<IAllowAnonymous>() is null &&
        (e.Metadata.GetOrderedMetadata<IAuthorizeData>().Count > 0 || e.Metadata.GetMetadata<AuthorizationPolicy>() is not null);

    [Fact]
    public void Every_endpoint_has_a_policy_or_is_listed_as_open()
    {
        var endpoints = Endpoints(Host());
        Assert.NotEmpty(endpoints);

        var unprotected = endpoints.Where(e => !IsProtected(e)).Select(Key).Distinct().Order().ToList();
        var unlisted = unprotected.Where(k => !Open.ContainsKey(k)).ToList();
        Assert.True(unlisted.Count == 0, "Точки без политики доступа и вне перечня открытых:\n" + string.Join("\n", unlisted));

        // Перечень не стареет: каждая открытая точка существует и действительно без политики.
        var stale = Open.Keys.Where(k => !unprotected.Contains(k)).ToList();
        Assert.True(stale.Count == 0, "В перечне открытых — точки, которых нет или которые защищены:\n" + string.Join("\n", stale));
    }

    [Fact]
    public async Task Every_protected_endpoint_answers_401_without_token()
    {
        var host = factory.WithWebHostBuilder(b => b.UseEnvironment("Testing"));
        var protectedEndpoints = Endpoints(host.Services).Where(IsProtected).ToList();
        Assert.True(protectedEndpoints.Count > 50, $"Закрытых точек подозрительно мало: {protectedEndpoints.Count}");

        // OpenIddict принимает только HTTPS.
        var client = host.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false
        });

        var wrong = new List<string>();
        foreach (var e in protectedEndpoints)
        {
            var method = e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.FirstOrDefault() ?? "GET";
            using var request = new HttpRequestMessage(new HttpMethod(method), Url(e.RoutePattern));
            if (method is "POST" or "PUT" or "PATCH")
            {
                var consumesMultipart = e.Metadata.GetMetadata<IAcceptsMetadata>()?.ContentTypes
                    .Contains("multipart/form-data", StringComparer.OrdinalIgnoreCase) == true;
                request.Content = consumesMultipart
                    ? new MultipartFormDataContent()
                    : new StringContent("{}", Encoding.UTF8, "application/json");
            }
            using var response = await client.SendAsync(request);
            var allowsCookie = e.Metadata.GetOrderedMetadata<IAuthorizeData>().Any(a => a.Policy == Policies.ImageReaders);
            var allowedRedirect = allowsCookie &&
                                  response.StatusCode == HttpStatusCode.Found &&
                                  response.Headers.Location?.AbsolutePath == "/Account/Login";
            if (response.StatusCode != HttpStatusCode.Unauthorized && !allowedRedirect)
                wrong.Add($"{Key(e)} → {(int)response.StatusCode}");
        }
        Assert.True(wrong.Count == 0, "Закрытые точки ответили анонимному запросу не 401:\n" + string.Join("\n", wrong));
    }

    // Адрес по шаблону маршрута: параметры — значения, проходящие ограничения (guid, int), иначе произвольная строка.
    private static string Url(RoutePattern pattern)
    {
        var parts = pattern.PathSegments.Select(s => string.Concat(s.Parts.Select(p => p switch
        {
            RoutePatternLiteralPart l => l.Content,
            RoutePatternSeparatorPart sep => sep.Content,
            RoutePatternParameterPart prm => prm.ParameterPolicies.Any(x => x.Content == "guid") ? Guid.NewGuid().ToString()
                : prm.ParameterPolicies.Any(x => x.Content is "int" or "long") ? "1"
                : "x",
            _ => ""
        })));
        return "/" + string.Join("/", parts);
    }
}
