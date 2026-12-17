using Microsoft.AspNetCore.Mvc;

namespace SessionPoc.Legacy.Controllers;

public sealed record SignInPage(string? ReturnUrl, string? Error);

public sealed class HomeController : Controller
{
    private static readonly Dictionary<string, string> Errors = new()
    {
        ["signin"] = "Sign-in did not complete. Please try again.",
        ["noportfolio"] = "Your account has no portfolio yet. Ask your administrator to assign one, then sign in again.",
    };

    /// <summary>The sign-in choice. returnUrl is passed on to both logins only if it is local.</summary>
    [HttpGet("/")]
    public IActionResult Index(string? returnUrl, string? error)
    {
        if (User.Identity?.IsAuthenticated == true)
            return LocalRedirect("/companies");

        return View(new SignInPage(
            Url.IsLocalUrl(returnUrl) ? returnUrl : null,
            error is not null ? Errors.GetValueOrDefault(error) : null));
    }
}
