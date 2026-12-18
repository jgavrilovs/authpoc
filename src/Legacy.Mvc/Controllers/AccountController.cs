using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SessionPoc.Legacy.Auth;
using SessionPoc.Session;

namespace SessionPoc.Legacy.Controllers;

public sealed class AccountController : Controller
{
    [HttpGet("/login/{idp}")]
    public IActionResult Login(string idp, string? returnUrl)
    {
        if (!OidcLogins.Schemes.Contains(idp))
            return NotFound();

        // Only local paths: a returnUrl pointing to another site is ignored.
        var target = Url.IsLocalUrl(returnUrl) ? returnUrl : "/companies";

        // Already signed in: a second login would write the new user into this session's existing key,
        // because the cookie handler renews a live session on sign-in instead of creating a new one.
        if (User.Identity?.IsAuthenticated == true)
            return LocalRedirect(target);

        return Challenge(new AuthenticationProperties { RedirectUri = target }, idp);
    }

    /// <summary>Confirm page, so the SPA can link to logout without needing an antiforgery token.</summary>
    [Authorize]
    [HttpGet("/logout")]
    public IActionResult ConfirmLogout() => View("Logout");

    /// <summary>
    /// Ends the session here (Cookies removes the ticket and the tokens from Redis), then at the user's own Keycloak realm,
    /// with the id token, read before, as id_token_hint.
    /// A request that is no longer signed in (session gone from Redis) just goes home: its antiforgery token was
    /// issued to the user and would fail now. A signed-in request still has its token checked; a token that fails
    /// (for example from a tab opened before another user signed in) goes to the confirm page, which has a fresh token,
    /// and the session is kept.
    /// </summary>
    [HttpPost("/logout")]
    [IgnoreAntiforgeryToken]
    public async Task<IActionResult> Logout([FromServices] IAntiforgery antiforgery)
    {
        if (User.Identity?.IsAuthenticated != true)
            return LocalRedirect("/");

        try
        {
            await antiforgery.ValidateRequestAsync(HttpContext);
        }
        catch (AntiforgeryValidationException)
        {
            return LocalRedirect("/logout");
        }

        await OidcLogins.SetIdTokenHintAsync(HttpContext);
        return SignOut(new AuthenticationProperties { RedirectUri = "/" }, SessionDefaults.Scheme, User.GetCurrentUser().Idp);
    }
}
