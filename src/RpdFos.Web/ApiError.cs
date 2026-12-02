using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Components.WebAssembly.Authentication;
using RpdFos.Web.Models;

namespace RpdFos.Web;

/// <summary>
/// Вид сбоя при обращении клиента к API: отделяет обрыв связи и 5xx (можно повторить) от 404, 401/403 и прикладных отказов.
/// </summary>
public enum ApiErrorKind
{
    ConnectionLoss,
    ServerError,
    NotFound,
    Unauthorized,
    Forbidden,
    Conflict,
    Validation,
    Unexpected
}

public sealed record ApiError(ApiErrorKind Kind, string Message, bool CanRetry);

/// <summary>
/// Единый разбор исключений и HTTP-ответов на клиенте (этап 8.1, шаг B2): обрыв связи, 5xx и 404 дают понятное
/// сообщение вместо полосы Blazor и <c>crit</c> в консоли, а 401/403/409/422 сохраняют прежнюю логику.
/// </summary>
public static class ApiErrorClassifier
{
    public const string ServerErrorMessage = "Ошибка на сервере. Повторите позже.";
    public const string NotFoundMessage = "Не найдено: возможно, удалено.";
    public const string UnauthorizedMessage = "Сеанс истёк. Войдите в систему снова.";
    public const string ForbiddenMessage = "Недостаточно прав для выполнения операции.";

    public static ApiError Classify(Exception exception)
    {
        var unwrapped = exception is AggregateException { InnerExceptions.Count: 1 } agg ? agg.InnerExceptions[0] : exception;
        return unwrapped switch
        {
            AccessTokenNotAvailableException => new(ApiErrorKind.Unauthorized, UnauthorizedMessage, CanRetry: false),
            HttpRequestException { StatusCode: null } => new(ApiErrorKind.ConnectionLoss, ConnectionLoss.Message, CanRetry: true),
            HttpRequestException { StatusCode: { } status } => Classify(status),
            TaskCanceledException or OperationCanceledException => new(ApiErrorKind.ConnectionLoss, ConnectionLoss.Message, CanRetry: true),
            _ => new(ApiErrorKind.Unexpected, "Произошла ошибка. Повторите позже.", CanRetry: true)
        };
    }

    public static ApiError Classify(HttpStatusCode statusCode) => (int)statusCode switch
    {
        >= 500 => new(ApiErrorKind.ServerError, ServerErrorMessage, CanRetry: true),
        404 => new(ApiErrorKind.NotFound, NotFoundMessage, CanRetry: false),
        401 => new(ApiErrorKind.Unauthorized, UnauthorizedMessage, CanRetry: false),
        403 => new(ApiErrorKind.Forbidden, ForbiddenMessage, CanRetry: false),
        409 => new(ApiErrorKind.Conflict, "Конфликт состояния или версии данных.", CanRetry: false),
        400 or 422 => new(ApiErrorKind.Validation, "Проверьте корректность введённых данных.", CanRetry: false),
        _ => new(ApiErrorKind.Unexpected, $"Ошибка запроса (код ответа {(int)statusCode}).", CanRetry: false)
    };

    /// <summary>
    /// Ожидаемый сбой сети или HTTP-ответ сервера: не требует записи критической ошибки в консоль.
    /// </summary>
    public static bool IsExpected(Exception exception)
    {
        var unwrapped = exception is AggregateException { InnerExceptions.Count: 1 } agg ? agg.InnerExceptions[0] : exception;
        return unwrapped is AccessTokenNotAvailableException or HttpRequestException or TaskCanceledException;
    }

    public static bool CanRetry(HttpStatusCode statusCode) => (int)statusCode >= 500;

    /// <summary>
    /// Читает JSON-описание ошибки из ответа без исключения, если прокси или 5xx вернули пустое тело или HTML.
    /// </summary>
    public static Task<DocumentProblem?> ReadProblemAsync(HttpResponseMessage response, CancellationToken ct = default) =>
        ReadProblemAsync<DocumentProblem>(response, ct);

    public static async Task<T?> ReadProblemAsync<T>(HttpResponseMessage response, CancellationToken ct = default)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(ct);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return default;
        }
    }

    /// <summary>
    /// Сообщение по неуспешному HTTP-ответу: 5xx и 404 переводятся в единый текст, а 401/403/409/422 берут текст ответа API.
    /// </summary>
    public static async Task<string> FormatFailureAsync(HttpResponseMessage response, string fallback, CancellationToken ct = default)
    {
        if ((int)response.StatusCode >= 500) return ServerErrorMessage;
        if (response.StatusCode == HttpStatusCode.NotFound) return NotFoundMessage;

        var problem = await ReadProblemAsync(response, ct);
        if (problem is null) return $"{fallback} (код ответа {(int)response.StatusCode}).";
        return problem.Detail is { Length: > 0 } detail
            ? string.IsNullOrEmpty(problem.Title) ? detail : $"{problem.Title}. {detail}"
            : problem.Title ?? $"{fallback} (код ответа {(int)response.StatusCode}).";
    }
}
