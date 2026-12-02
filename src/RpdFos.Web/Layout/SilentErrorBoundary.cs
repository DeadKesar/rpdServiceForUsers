using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Authentication;

namespace RpdFos.Web.Layout;

/// <summary>
/// Граница ошибок, не пишущая <c>error</c>/<c>crit</c> в консоль при ожидаемых сбоях сети и HTTP-ответах сервера,
/// а истёкший токен переводящая на вход как на обычных страницах.
/// </summary>
public sealed class SilentErrorBoundary : ErrorBoundary
{
    protected override Task OnErrorAsync(Exception exception)
    {
        if (exception is AccessTokenNotAvailableException tokenEx)
        {
            tokenEx.Redirect();
            return Task.CompletedTask;
        }
        return ApiErrorClassifier.IsExpected(exception) ? Task.CompletedTask : base.OnErrorAsync(exception);
    }
}
