using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using RpdFos.Web.Models;
using RpdFos.Web.Pages;
using Xunit;

namespace RpdFos.Api.Tests.Client;

/// <summary>
/// Панель печати (этап 8.1, шаг B2): список формирований запрашивается при смене документа, а не при каждой
/// перерисовке родительского редактора с новым делегатом <c>BeforePrint</c>; сбой загрузки показывает сообщение и «Повторить».
/// </summary>
public sealed class PrintPanelTests
{
    [Fact]
    public async Task PrintPanel_loads_generations_once_per_document_even_when_BeforePrint_delegate_changes()
    {
        var server = new FakePrintServer();
        await using var provider = BuildServices(server);
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());

        var doc1 = Guid.NewGuid();
        var doc2 = Guid.NewGuid();
        PrintPanelHost? host = null;

        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            await renderer.RenderComponentAsync<PrintPanelHost>(ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(PrintPanelHost.DocumentId)] = doc1,
                [nameof(PrintPanelHost.OnCreated)] = (Action<PrintPanelHost>)(h => host = h)
            }));
            Assert.Equal(1, server.GenerationsCount(doc1));

            // Родитель перерисовался (например, при автосохранении или уходе из поля) и передал новый экземпляр делегата.
            await host!.RerenderAsync(doc1);
            Assert.Equal(1, server.GenerationsCount(doc1));

            // При переходе к другому документу список запрашивается для нового DocumentId.
            await host.RerenderAsync(doc2);
            Assert.Equal(1, server.GenerationsCount(doc2));
        });
    }

    [Fact]
    public async Task PrintPanel_shows_server_error_with_retry_when_generations_request_returns_500()
    {
        var server = new FakePrintServer { Status = HttpStatusCode.InternalServerError };
        await using var provider = BuildServices(server);
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());

        var doc = Guid.NewGuid();
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var panel = await renderer.RenderComponentAsync<PrintPanel>(ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(PrintPanel.DocumentId)] = doc
            }));
            return WebUtility.HtmlDecode(panel.ToHtmlString());
        });

        Assert.Contains("Ошибка на сервере", html);
        Assert.Contains("Повторить", html);
    }

    private static ServiceProvider BuildServices(FakePrintServer server)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(new HttpClient(server) { BaseAddress = new Uri("https://localhost/") });
        services.AddSingleton<IJSRuntime, NoOpJsRuntime>();
        return services.BuildServiceProvider();
    }

    private sealed class PrintPanelHost : ComponentBase
    {
        [Parameter] public Guid DocumentId { get; set; }
        [Parameter] public Action<PrintPanelHost>? OnCreated { get; set; }

        protected override void OnInitialized() => OnCreated?.Invoke(this);

        public Task RerenderAsync(Guid nextDocumentId)
        {
            DocumentId = nextDocumentId;
            return InvokeAsync(StateHasChanged);
        }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<PrintPanel>(0);
            builder.AddComponentParameter(1, nameof(PrintPanel.DocumentId), DocumentId);
            // При каждой отрисовке создаётся новый делегат — так ведёт себя родительский DocumentEditor.
            builder.AddComponentParameter(2, nameof(PrintPanel.BeforePrint), (Func<Task<bool>>)(() => Task.FromResult(true)));
            builder.CloseComponent();
        }
    }

    private sealed class FakePrintServer : HttpMessageHandler
    {
        private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
        private readonly List<string> _paths = [];

        public HttpStatusCode? Status { get; set; }

        public int GenerationsCount(Guid id) => _paths.Count(p => p == $"/api/documents/{id}/generations");

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _paths.Add(request.RequestUri!.AbsolutePath);
            if (Status is { } status) return Task.FromResult(new HttpResponseMessage(status));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(Array.Empty<GenerationItem>(), options: Web)
            });
        }
    }

    private sealed class NoOpJsRuntime : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => ValueTask.FromResult(default(TValue)!);
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => ValueTask.FromResult(default(TValue)!);
    }
}
