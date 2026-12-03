using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OpenIddict.Abstractions;
using RpdFos.Core.Data.Entities;

namespace RpdFos.Api.Pages.Account;

/// <summary>
/// Страница входа. Сюда сервер авторизации отправляет пользователя, который ещё не вошёл;
/// после входа он возвращается по ReturnUrl к выдаче кода авторизации.
/// Регистрации нет: учётные записи создаёт Администратор.
/// </summary>
public class LoginModel(SignInManager<AppUser> signIn, UserManager<AppUser> users, IOpenIddictTokenManager tokens) : PageModel
{
    [BindProperty, Required(ErrorMessage = "Введите email")]
    public string Email { get; set; } = "";

    [BindProperty, Required(ErrorMessage = "Введите пароль"), DataType(DataType.Password)]
    public string Password { get; set; } = "";

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    public string? Error { get; private set; }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
            return Page();

        // Имя пользователя совпадает с email. Временный пароль проверяется со счётчиком попыток, но без открытия сеанса.
        if (await users.FindByNameAsync(Email) is not { } user)
        {
            Error = "Неверный email или пароль.";
            return Page();
        }

        var wasLocked = await users.IsLockedOutAsync(user);
        var result = user.MustChangePassword
            ? await signIn.CheckPasswordSignInAsync(user, Password, lockoutOnFailure: true)
            : await signIn.PasswordSignInAsync(user, Password, isPersistent: false, lockoutOnFailure: true);

        if (!result.Succeeded)
        {
            if (result.IsLockedOut && !wasLocked)
                await tokens.RevokeBySubjectAsync(await users.GetUserIdAsync(user));
            Error = !result.IsLockedOut ? "Неверный email или пароль."
                : user.IsDisabled ? "Учётная запись отключена администратором."
                : "Учётная запись временно заблокирована после нескольких неудачных попыток. Попробуйте позже.";
            return Page();
        }

        if (user.MustChangePassword)
        {
            TempData[ChangePasswordModel.TemporaryEmailKey] = user.Email;
            return RedirectToPage("ChangePassword", new { ReturnUrl });
        }
        return LocalRedirect(Url.IsLocalUrl(ReturnUrl) ? ReturnUrl! : "/");
    }
}
