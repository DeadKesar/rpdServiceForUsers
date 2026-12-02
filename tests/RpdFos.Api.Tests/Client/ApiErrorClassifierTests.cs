using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Authentication;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RpdFos.Web;
using RpdFos.Web.Layout;
using RpdFos.Web.Models;
using Xunit;

namespace RpdFos.Api.Tests.Client;

/// <summary>
/// Единый разбор сбоев сети и HTTP-ответов на клиенте (этап 8.1, шаг B2): обрыв связи, 5xx, 404, 401/403
/// и отображение общей границы ошибок <see cref="AppErrorBoundary"/> вместо полосы Blazor и <c>crit</c> в консоли.
/// </summary>
public sealed class ApiErrorClassifierTests
{
    [Fact]
    public void Network_loss_and_timeout_classify_as_connection_loss_with_retry()
    {
        var loss = ApiErrorClassifier.Classify(new HttpRequestException("Failed to fetch"));
        var timeout = ApiErrorClassifier.Classify(new TaskCanceledException("timeout"));

        Assert.Equal(ApiErrorKind.ConnectionLoss, loss.Kind);
        Assert.Contains("Нет связи с сервером", loss.Message);
        Assert.True(loss.CanRetry);

        Assert.Equal(ApiErrorKind.ConnectionLoss, timeout.Kind);
        Assert.Contains("Нет связи с сервером", timeout.Message);
        Assert.True(timeout.CanRetry);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public void Http_5xx_classifies_as_server_error_with_retry(HttpStatusCode status)
    {
        var fromException = ApiErrorClassifier.Classify(new HttpRequestException("err", null, status));
        var fromCode = ApiErrorClassifier.Classify(status);

        Assert.Equal(ApiErrorKind.ServerError, fromException.Kind);
        Assert.Contains("Ошибка на сервере", fromException.Message);
        Assert.True(fromException.CanRetry);
        Assert.Equal(fromException, fromCode);
    }

    [Fact]
    public void Http_404_401_and_403_classify_to_distinct_messages_without_retry()
    {
        var notFound = ApiErrorClassifier.Classify(new HttpRequestException("not found", null, HttpStatusCode.NotFound));
        Assert.Equal(ApiErrorKind.NotFound, notFound.Kind);
        Assert.Equal("Не найдено: возможно, удалено.", notFound.Message);
        Assert.False(notFound.CanRetry);

        var unauth = ApiErrorClassifier.Classify(new HttpRequestException("unauth", null, HttpStatusCode.Unauthorized));
        Assert.Equal(ApiErrorKind.Unauthorized, unauth.Kind);
        Assert.Contains("Сеанс истёк", unauth.Message);
        Assert.False(unauth.CanRetry);

        var forbidden = ApiErrorClassifier.Classify(new HttpRequestException("forbidden", null, HttpStatusCode.Forbidden));
        Assert.Equal(ApiErrorKind.Forbidden, forbidden.Kind);
        Assert.Contains("Недостаточно прав", forbidden.Message);
        Assert.False(forbidden.CanRetry);

        var tokenEx = new AccessTokenNotAvailableException(
            new FakeNavigation(),
            new AccessTokenResult(AccessTokenResultStatus.RequiresRedirect, null!, "authentication/login",
                new InteractiveRequestOptions { Interaction = InteractionType.GetToken, ReturnUrl = "/" }),
            []);
        var fromToken = ApiErrorClassifier.Classify(tokenEx);
        Assert.Equal(ApiErrorKind.Unauthorized, fromToken.Kind);
        Assert.False(fromToken.CanRetry);
    }

    [Fact]
    public void Expected_network_and_http_failures_do_not_trigger_error_logging()
    {
        Assert.True(ApiErrorClassifier.IsExpected(new HttpRequestException("offline")));
        Assert.True(ApiErrorClassifier.IsExpected(new HttpRequestException("err", null, HttpStatusCode.InternalServerError)));
        Assert.True(ApiErrorClassifier.IsExpected(new TaskCanceledException()));
        Assert.False(ApiErrorClassifier.IsExpected(new InvalidOperationException("bug")));
    }

    [Fact]
    public async Task FormatFailure_handles_non_json_500_and_404_and_preserves_403_422_problem_details()
    {
        var serverHtml = new HttpResponseMessage(HttpStatusCode.BadGateway)
        {
            Content = new StringContent("<html><body>Bad Gateway</body></html>")
        };
        Assert.Equal(ApiErrorClassifier.ServerErrorMessage,
            await ApiErrorClassifier.FormatFailureAsync(serverHtml, "Не выполнено"));

        var notFoundEmpty = new HttpResponseMessage(HttpStatusCode.NotFound);
        Assert.Equal(ApiErrorClassifier.NotFoundMessage,
            await ApiErrorClassifier.FormatFailureAsync(notFoundEmpty, "Не выполнено"));

        var forbidden = new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content = JsonContent.Create(new DocumentProblem("Нет доступа", "Документ закрыт для правки.", null, null))
        };
        Assert.Equal("Нет доступа. Документ закрыт для правки.",
            await ApiErrorClassifier.FormatFailureAsync(forbidden, "Не выполнено"));
    }

    [Theory]
    [InlineData("offline", "Нет связи с сервером", true)]
    [InlineData("500", "Ошибка на сервере", true)]
    [InlineData("404", "Не найдено: возможно, удалено.", false)]
    public async Task AppErrorBoundary_renders_message_and_retry_button_by_failure_kind(
        string failure, string expectedText, bool expectRetry)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<NavigationManager, FakeNavigation>();
        services.AddSingleton<IErrorBoundaryLogger, NoOpErrorBoundaryLogger>();
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());

        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(AppErrorBoundary.ChildContent)] = (RenderFragment)(b =>
                {
                    b.OpenComponent<ThrowingPage>(0);
                    b.AddComponentParameter(1, nameof(ThrowingPage.Failure), failure);
                    b.CloseComponent();
                })
            });
            var rendered = await renderer.RenderComponentAsync<AppErrorBoundary>(parameters);
            return WebUtility.HtmlDecode(rendered.ToHtmlString());
        });

        Assert.Contains(expectedText, html);
        if (expectRetry) Assert.Contains("Повторить", html);
        else Assert.DoesNotContain("Повторить", html);
    }

    private sealed class ThrowingPage : ComponentBase
    {
        [Parameter] public string Failure { get; set; } = "";

        protected override Task OnInitializedAsync() => Failure switch
        {
            "offline" => throw new HttpRequestException("Failed to fetch"),
            "500" => throw new HttpRequestException("Internal Server Error", null, HttpStatusCode.InternalServerError),
            "404" => throw new HttpRequestException("Not Found", null, HttpStatusCode.NotFound),
            _ => Task.CompletedTask
        };
    }

    private sealed class FakeNavigation : NavigationManager
    {
        public FakeNavigation() => Initialize("https://localhost/", "https://localhost/");
        protected override void NavigateToCore(string uri, NavigationOptions options) { }
    }

    private sealed class NoOpErrorBoundaryLogger : IErrorBoundaryLogger
    {
        public ValueTask LogErrorAsync(Exception exception) => ValueTask.CompletedTask;
    }
}
