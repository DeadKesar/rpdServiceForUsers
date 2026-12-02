using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using RpdFos.Web;
using RpdFos.Web.Documents;
using RpdFos.Web.Models;
using Xunit;

namespace RpdFos.Api.Tests.Client;

/// <summary>
/// Логика сохранения раздела в редакторе (этап 8.1, шаг B2): обрыв связи или 5xx не теряет несохранённый ввод
/// и не портит версию; после возврата связи повторное сохранение записывает ввод без ложного конфликта версий.
/// </summary>
public sealed class DocumentSaveSessionTests
{
    private static readonly Guid DocumentId = Guid.NewGuid();
    private static readonly Func<DocumentProblem, Task<bool>> DeclineConfirm = _ => Task.FromResult(false);

    private static (DocumentSaveSession Session, JsonObject Payload, FakeSaveServer Server, HttpClient Http) Create()
    {
        var session = new DocumentSaveSession();
        session.Reset(version: 3, status: "draft", statusTitle: "Черновик");
        var payload = new JsonObject
        {
            ["general"] = new JsonObject { ["goal"] = "Исходная цель" }
        };
        var server = new FakeSaveServer();
        var http = new HttpClient(server) { BaseAddress = new Uri("https://localhost/") };
        return (session, payload, server, http);
    }

    private static SectionSaved SavedResponse(int version, string goalText) => new(
        version,
        "draft",
        "Черновик",
        new SectionState("general", "Общие сведения", true, null, SectionFills.Complete, [], []),
        DateTimeOffset.UtcNow,
        Payload: JsonDocument.Parse(JsonSerializer.Serialize(new { general = new { goal = goalText } })).RootElement);

    [Fact]
    public async Task Unsaved_input_stays_on_connection_loss_and_saves_without_conflict_after_recovery()
    {
        var (session, payload, server, http) = Create();
        session.ApplyDocumentSaved(new DocumentSaved(3, "saved_draft", "Сохранённый черновик", DateTimeOffset.UtcNow));
        Assert.Equal("saved_draft", session.Status);
        session.MarkEdited();
        payload["general"]!["goal"] = "Несохранённый текст после правки";

        server.Throw = new HttpRequestException("Failed to fetch");
        var failed = await session.SaveSectionAsync(http, DocumentId, "general", payload, DeclineConfirm);

        Assert.Equal(SectionSaveStatus.Failed, failed.Status);
        Assert.Equal(ConnectionLoss.Message, failed.Message);
        Assert.True(failed.CanRetry);
        Assert.True(session.Dirty);
        Assert.Equal(3, session.Version);
        Assert.False(session.Conflict);
        Assert.Equal("Несохранённый текст после правки", payload["general"]!["goal"]!.GetValue<string>());

        // Связь вернулась: автосохранение или кнопка «Сохранить» / «Повторить» отправляет прежнюю версию 3 и тот же ввод.
        server.Throw = null;
        server.NextSaved = SavedResponse(version: 4, goalText: "Несохранённый текст после правки");

        var saved = await session.SaveSectionAsync(http, DocumentId, "general", payload, DeclineConfirm);

        Assert.Equal(SectionSaveStatus.Saved, saved.Status);
        Assert.False(session.Dirty);
        Assert.Equal(4, session.Version);
        Assert.Equal("draft", session.Status);
        Assert.False(session.Conflict);
        Assert.NotNull(session.SavedAt);
        Assert.Equal(2, server.SentVersions.Count);
        Assert.All(server.SentVersions, v => Assert.Equal(3, v));
        Assert.Equal("Несохранённый текст после правки", server.LastGoalText);
    }

    [Fact]
    public async Task Server_500_with_non_json_body_preserves_input_and_allows_retry()
    {
        var (session, payload, server, http) = Create();
        session.MarkEdited();
        payload["general"]!["goal"] = "Важный абзац";

        server.Status = HttpStatusCode.BadGateway;
        server.RawBody = "<html>502 Bad Gateway</html>";

        var failed = await session.SaveSectionAsync(http, DocumentId, "general", payload, DeclineConfirm);

        Assert.Equal(SectionSaveStatus.Failed, failed.Status);
        Assert.Equal(ApiErrorClassifier.ServerErrorMessage, failed.Message);
        Assert.True(failed.CanRetry);
        Assert.True(session.Dirty);
        Assert.Equal(3, session.Version);
        Assert.Equal("Важный абзац", payload["general"]!["goal"]!.GetValue<string>());

        server.Status = null;
        server.RawBody = null;
        server.NextSaved = SavedResponse(version: 4, goalText: "Важный абзац");

        var saved = await session.SaveSectionAsync(http, DocumentId, "general", payload, DeclineConfirm);

        Assert.Equal(SectionSaveStatus.Saved, saved.Status);
        Assert.False(session.Dirty);
        Assert.Equal(4, session.Version);
    }

    [Fact]
    public async Task Edits_made_while_save_is_in_flight_keep_dirty_and_are_not_overwritten()
    {
        var (session, payload, server, http) = Create();
        session.MarkEdited();
        payload["general"]!["goal"] = "Первый вариант";

        var gate = server.HoldNextResponse();
        server.NextSaved = SavedResponse(version: 4, goalText: "Первый вариант");

        var saveTask = session.SaveSectionAsync(http, DocumentId, "general", payload, DeclineConfirm);
        await server.WaitUntilRequestedAsync();

        // Пока первый запрос идёт, пользователь продолжает печатать.
        session.MarkEdited();
        payload["general"]!["goal"] = "Более свежий ввод";
        gate.SetResult();

        var outcome = await saveTask;

        Assert.Equal(SectionSaveStatus.Saved, outcome.Status);
        Assert.False(outcome.CanUpdatePayload);
        Assert.True(session.Dirty);
        Assert.Equal(4, session.Version);
        Assert.Equal("Более свежий ввод", payload["general"]!["goal"]!.GetValue<string>());
    }

    [Fact]
    public async Task Version_conflict_409_marks_conflict_and_keeps_unsaved_input()
    {
        var (session, payload, server, http) = Create();
        session.MarkEdited();
        payload["general"]!["goal"] = "Текст при конфликте";

        server.Status = HttpStatusCode.Conflict;
        server.Problem = new DocumentProblem("Конфликт версий", "Версия устарела.", null, null);

        var outcome = await session.SaveSectionAsync(http, DocumentId, "general", payload, DeclineConfirm);

        Assert.Equal(SectionSaveStatus.Conflict, outcome.Status);
        Assert.True(session.Conflict);
        Assert.True(session.Dirty);
        Assert.Equal(3, session.Version);
        Assert.Equal("Текст при конфликте", payload["general"]!["goal"]!.GetValue<string>());
    }

    [Fact]
    public async Task Validation_422_keeps_input_returns_errors_and_is_not_retried_as_network_error()
    {
        var (session, payload, server, http) = Create();
        session.MarkEdited();
        payload["general"]!["goal"] = "";

        server.Status = HttpStatusCode.UnprocessableEntity;
        server.Problem = new DocumentProblem("Раздел заполнен с ошибками", null,
            Errors: [new FieldError("/general/goal", "Обязательное поле не заполнено")], DocumentId: null);

        var outcome = await session.SaveSectionAsync(http, DocumentId, "general", payload, DeclineConfirm);

        Assert.Equal(SectionSaveStatus.Failed, outcome.Status);
        Assert.False(outcome.CanRetry);
        Assert.Equal("Раздел заполнен с ошибками", outcome.Message);
        Assert.Single(outcome.Errors!);
        Assert.True(session.Dirty);
        Assert.Equal(3, session.Version);
    }

    private sealed class FakeSaveServer : HttpMessageHandler
    {
        private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
        private readonly TaskCompletionSource _requested = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource? _gate;

        public Exception? Throw { get; set; }
        public HttpStatusCode? Status { get; set; }
        public string? RawBody { get; set; }
        public DocumentProblem? Problem { get; set; }
        public SectionSaved? NextSaved { get; set; }
        public List<int> SentVersions { get; } = [];
        public string? LastGoalText { get; private set; }

        public TaskCompletionSource HoldNextResponse() => _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task WaitUntilRequestedAsync()
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await _requested.Task.WaitAsync(cts.Token);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(cancellationToken);
            SentVersions.Add(body.GetProperty("version").GetInt32());
            LastGoalText = body.GetProperty("value").GetProperty("goal").GetString();
            _requested.TrySetResult();

            if (Interlocked.Exchange(ref _gate, null) is { } gate) await gate.Task;
            if (Throw is not null) throw Throw;

            if (Status is { } status)
            {
                var response = new HttpResponseMessage(status);
                if (RawBody is not null) response.Content = new StringContent(RawBody);
                else if (Problem is not null) response.Content = JsonContent.Create(Problem, options: Web);
                return response;
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(NextSaved!, options: Web)
            };
        }
    }
}
