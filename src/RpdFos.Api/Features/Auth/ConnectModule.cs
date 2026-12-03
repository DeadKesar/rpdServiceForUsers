using System.Security.Claims;
using Carter;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using RpdFos.Api.Pages.Account;
using RpdFos.Core.Data.Entities;
using RpdFos.Core.Directory;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace RpdFos.Api.Features.Auth;

/// <summary>
/// Конечные точки OpenID Connect сервера авторизации OpenIddict (внутри хоста API).
/// По образцу официального примера OpenIddict «Balosar», упрощено для собственного клиента:
/// без экрана согласия и без внешних провайдеров входа.
/// </summary>
public class ConnectModule : ICarterModule
{
    public void AddRoutes(IEndpointRouteBuilder app)
    {
        app.MapMethods("/connect/authorize", ["GET", "POST"], Authorize).ExcludeFromDescription();
        app.MapPost("/connect/token", Exchange).ExcludeFromDescription();
        app.MapMethods("/connect/logout", ["GET", "POST"], Logout).ExcludeFromDescription();
    }

    // Запрос кода авторизации. Пользователь не вошёл — отправляем на страницу входа
    // и возвращаемся сюда же; вошёл — выдаём код (экран согласия не нужен: клиент свой).
    private static async Task<IResult> Authorize(HttpContext http, UserManager<AppUser> users, SignInManager<AppUser> signIn,
        DirectoryAccounts directory, ITempDataDictionaryFactory tempData, CancellationToken ct)
    {
        var request = http.GetOpenIddictServerRequest()
            ?? throw new InvalidOperationException("Запрос OpenID Connect не найден.");

        var auth = await http.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        // Пароль, заданный администратором, надо сменить до входа в приложение (этап 8, A7). Обычно это выясняет страница
        // входа, но сеанс мог быть открыт до того, как администратор задал новый пароль: такого не пускаем дальше.
        var user = auth.Succeeded ? await users.GetUserAsync(auth.Principal!) : null;
        var available = user is not null && await signIn.CanSignInAsync(user) && !await users.IsLockedOutAsync(user)
            && await directory.FindIdBySubjectAsync(await users.GetUserIdAsync(user), ct) is not null;
        var mustChange = available && user is { MustChangePassword: true };
        if (available && !mustChange)
            available = await signIn.ValidateSecurityStampAsync(auth.Principal) is not null;
        if (auth.Succeeded && (!available || mustChange))
            await http.SignOutAsync(IdentityConstants.ApplicationScheme);
        // Тихий вход клиента (prompt=none) не вошедшему — сразу login_required, как в образцах OpenIddict. Иначе
        // скрытое окно клиента открывает страницу входа и клиент ждёт ответа до тайм-аута, ~10 с (этап 6, A4).
        if ((!available || mustChange) && request.HasPromptValue(PromptValues.None))
            return Results.Forbid(
                new AuthenticationProperties(new Dictionary<string, string?>
                {
                    [OpenIddictServerAspNetCoreConstants.Properties.Error] = Errors.LoginRequired,
                    [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = "Пользователь не вошёл в систему."
                }),
                [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
        if (!available || user is null)
            return Results.Challenge(
                new AuthenticationProperties
                {
                    RedirectUri = http.Request.PathBase + http.Request.Path + http.Request.QueryString
                },
                [IdentityConstants.ApplicationScheme]);

        if (mustChange)
        {
            // Адрес нужен форме смены пароля, но не должен попадать в URL и журнал запросов.
            var data = tempData.GetTempData(http);
            data[ChangePasswordModel.TemporaryEmailKey] = user.Email;
            data.Save();
            var back = http.Request.PathBase + http.Request.Path + http.Request.QueryString;
            return Results.Redirect($"{http.Request.PathBase}/Account/ChangePassword?ReturnUrl={Uri.EscapeDataString(back)}");
        }

        var identity = new ClaimsIdentity(
            authenticationType: TokenValidationParameters.DefaultAuthenticationType,
            nameType: Claims.Name,
            roleType: Claims.Role);
        await SetUserClaimsAsync(identity, users, user);

        identity.SetScopes(request.GetScopes());
        identity.SetDestinations(GetDestinations);

        return Results.SignIn(new ClaimsPrincipal(identity),
            authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    // Обмен кода авторизации (или refresh-токена) на токены доступа и идентификации.
    private static async Task<IResult> Exchange(
        HttpContext http, UserManager<AppUser> users, SignInManager<AppUser> signIn, DirectoryAccounts directory, CancellationToken ct)
    {
        var request = http.GetOpenIddictServerRequest()
            ?? throw new InvalidOperationException("Запрос OpenID Connect не найден.");
        if (!request.IsAuthorizationCodeGrantType() && !request.IsRefreshTokenGrantType())
            throw new InvalidOperationException("Этот тип гранта не поддерживается.");

        // Данные, сохранённые в коде авторизации или refresh-токене.
        var result = await http.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        var user = await users.FindByIdAsync(result.Principal!.GetClaim(Claims.Subject)!);
        // Отключённая администратором учётная запись (бессрочная блокировка) не получает и не обновляет токены.
        // Так же — не обновляет токены тот, кому администратор задал временный пароль и кто его ещё не сменил (этап 8, A7):
        // приложение откроется только после смены, через страницу входа.
        if (user is null || user.MustChangePassword || !await signIn.CanSignInAsync(user) || await users.IsLockedOutAsync(user)
            || await directory.FindIdBySubjectAsync(await users.GetUserIdAsync(user), ct) is null)
            return Results.Forbid(
                new AuthenticationProperties(new Dictionary<string, string?>
                {
                    [OpenIddictServerAspNetCoreConstants.Properties.Error] = Errors.InvalidGrant,
                    [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] =
                        "Учётная запись недоступна для входа."
                }),
                [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);

        // Свежие данные пользователя поверх сохранённых: роль или ФИО могли измениться.
        var identity = new ClaimsIdentity(result.Principal!.Claims,
            authenticationType: TokenValidationParameters.DefaultAuthenticationType,
            nameType: Claims.Name,
            roleType: Claims.Role);
        await SetUserClaimsAsync(identity, users, user);
        identity.SetDestinations(GetDestinations);

        return Results.SignIn(new ClaimsPrincipal(identity),
            authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    // Выход: закрыть сессию входа и вернуть пользователя в веб-приложение.
    private static async Task<IResult> Logout(SignInManager<AppUser> signIn)
    {
        await signIn.SignOutAsync();
        return Results.SignOut(
            new AuthenticationProperties { RedirectUri = "/" },
            [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
    }

    private static async Task SetUserClaimsAsync(ClaimsIdentity identity, UserManager<AppUser> users, AppUser user)
    {
        identity.SetClaim(Claims.Subject, await users.GetUserIdAsync(user))
                .SetClaim(Claims.Email, await users.GetEmailAsync(user))
                .SetClaim(Claims.Name, user.FullName)
                .SetClaim(Claims.PreferredUsername, await users.GetUserNameAsync(user))
                .SetClaims(Claims.Role, [.. await users.GetRolesAsync(user)]);
    }

    // В какие токены попадает каждое утверждение: по умолчанию — никуда.
    private static IEnumerable<string> GetDestinations(Claim claim)
    {
        switch (claim.Type)
        {
            case Claims.Name or Claims.PreferredUsername:
                yield return Destinations.AccessToken;
                if (claim.Subject!.HasScope(Scopes.Profile))
                    yield return Destinations.IdentityToken;
                yield break;

            case Claims.Email:
                yield return Destinations.AccessToken;
                if (claim.Subject!.HasScope(Scopes.Email))
                    yield return Destinations.IdentityToken;
                yield break;

            case Claims.Role:
                yield return Destinations.AccessToken;
                if (claim.Subject!.HasScope(Scopes.Roles))
                    yield return Destinations.IdentityToken;
                yield break;

            // Штамп безопасности — секрет, в токены не попадает.
            case "AspNet.Identity.SecurityStamp":
                yield break;

            default:
                yield return Destinations.AccessToken;
                yield break;
        }
    }
}
