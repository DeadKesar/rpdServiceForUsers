using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Components.WebAssembly.Authentication;
using RpdFos.Web.Models;

namespace RpdFos.Web.Documents;

public enum SectionSaveStatus
{
    NotNeeded,
    Blocked,
    Saved,
    ReturnedToAuthor,
    CancelledByReviewer,
    Conflict,
    Failed,
    TokenUnavailable
}

public sealed record SectionSaveOutcome(
    SectionSaveStatus Status,
    SectionSaved? Saved = null,
    bool CanUpdatePayload = false,
    string? Message = null,
    List<FieldError>? Errors = null,
    bool CanRetry = false,
    AccessTokenNotAvailableException? TokenException = null);

/// <summary>
/// Состояние и логика сохранения открытого раздела документа (этап 8.1, шаг B2): отделяет управление
/// <c>version</c>, <c>dirty</c>, <c>edits</c> и конфликтом от разметки редактора, чтобы при обрыве связи
/// или 5xx несохранённый ввод оставался в форме и после возврата связи сохранялся без ложного конфликта.
/// </summary>
public sealed class DocumentSaveSession
{
    public const string TakenByReviewer = "Документ взят на проверку методистом";
    public const string StatusForced = "Статус документа изменён администратором";

    public int Version { get; private set; }
    public string Status { get; private set; } = "";
    public string StatusTitle { get; private set; } = "";
    public DateTimeOffset? SavedAt { get; private set; }
    public bool Dirty { get; private set; }
    public int Edits { get; private set; }
    public bool Busy { get; private set; }
    public bool Conflict { get; private set; }
    public string? ConflictTitle { get; private set; }

    public void Reset(int version, string status, string statusTitle)
    {
        Version = version;
        Status = status;
        StatusTitle = statusTitle;
        Dirty = false;
        Conflict = false;
        ConflictTitle = null;
    }

    public bool MarkEdited()
    {
        Edits++;
        if (Dirty) return false;
        Dirty = true;
        return true;
    }

    public void MarkChanged()
    {
        Edits++;
        Dirty = true;
    }

    public void MarkClean() => Dirty = false;

    public void ApplyDocumentSaved(DocumentSaved saved)
    {
        Version = saved.Version;
        Status = saved.Status;
        StatusTitle = saved.StatusTitle;
        SavedAt = saved.SavedAt;
    }

    public bool TryMarkConflict(HttpResponseMessage response, DocumentProblem? problem)
    {
        if (response.StatusCode != HttpStatusCode.Conflict || problem?.Title is not ("Конфликт версий" or TakenByReviewer or StatusForced))
            return false;
        Conflict = true;
        ConflictTitle = problem.Title is TakenByReviewer or StatusForced ? $"{problem.Title}." : null;
        return true;
    }

    // При переименовании и удалении обе таблицы паспорта меняются вместе с банком, с той же версией документа.
    public sealed record SectionBody(int Version, JsonNode? Value, JsonNode? Passport, bool ConfirmReturn = false);

    public static SectionBody SectionRequest(int version, string section, JsonObject payload) =>
        new(version, payload[section]?.DeepClone(), section == "task_bank" ? payload["passport"]?.DeepClone() : null);

    public async Task<SectionSaveOutcome> SaveSectionAsync(
        HttpClient http,
        Guid documentId,
        string? section,
        JsonObject? payload,
        Func<DocumentProblem, Task<bool>> confirmReturn,
        CancellationToken ct = default)
    {
        if (!Dirty) return new(SectionSaveStatus.NotNeeded);
        if (Conflict || Busy || section is null || payload is null) return new(SectionSaveStatus.Blocked);

        Busy = true;
        try
        {
            var at = Edits;
            var body = SectionRequest(Version, section, payload);
            var response = await http.PatchAsJsonAsync($"api/documents/{documentId}/sections/{section}", body, ct);
            var problem = response.IsSuccessStatusCode ? null : await ApiErrorClassifier.ReadProblemAsync(response, ct);
            var returnProblem = problem is { ConfirmReturn: true } ? problem : null;

            // Исправление принятого документа его ломает (этап 5.2): причины — исправляющему, возврат автору — по согласию.
            if (returnProblem is not null)
            {
                if (!await confirmReturn(returnProblem))
                    return new(SectionSaveStatus.CancelledByReviewer);

                response = await http.PatchAsJsonAsync(
                    $"api/documents/{documentId}/sections/{section}",
                    body with { ConfirmReturn = true },
                    ct);
                problem = response.IsSuccessStatusCode ? null : await ApiErrorClassifier.ReadProblemAsync(response, ct);
            }

            if (response.IsSuccessStatusCode && await response.Content.ReadFromJsonAsync<SectionSaved>(ct) is { } saved)
            {
                if (returnProblem is not null && saved.Status != Status)
                    return new(SectionSaveStatus.ReturnedToAuthor, Saved: saved);

                Version = saved.Version;
                Status = saved.Status;
                StatusTitle = saved.StatusTitle;
                SavedAt = saved.SavedAt;

                var canUpdatePayload = Edits == at;
                if (canUpdatePayload && saved.Payload is { ValueKind: JsonValueKind.Object } server)
                {
                    foreach (var p in server.EnumerateObject())
                        payload[p.Name] = JsonNode.Parse(p.Value.GetRawText());
                }

                // Введённое во время запроса в сохранённое значение не попало — признак остаётся.
                Dirty = Edits != at;
                return new(SectionSaveStatus.Saved, Saved: saved, CanUpdatePayload: canUpdatePayload);
            }

            if (TryMarkConflict(response, problem))
                return new(SectionSaveStatus.Conflict);

            if ((int)response.StatusCode >= 500 || response.StatusCode == HttpStatusCode.NotFound)
            {
                var err = ApiErrorClassifier.Classify(response.StatusCode);
                return new(SectionSaveStatus.Failed, Message: err.Message, CanRetry: err.CanRetry);
            }

            var message = problem?.Title ?? $"Раздел не сохранён (код ответа {(int)response.StatusCode}).";
            var errors = problem?.Errors ?? [];
            if (errors.Count == 0 && problem?.Detail is { } detail) message += ". " + detail;
            return new(SectionSaveStatus.Failed, Message: message, Errors: errors);
        }
        catch (AccessTokenNotAvailableException e)
        {
            return new(SectionSaveStatus.TokenUnavailable, TokenException: e);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            var err = ApiErrorClassifier.Classify(e);
            return new(SectionSaveStatus.Failed, Message: err.Message, CanRetry: err.CanRetry);
        }
        finally
        {
            Busy = false;
        }
    }
}
