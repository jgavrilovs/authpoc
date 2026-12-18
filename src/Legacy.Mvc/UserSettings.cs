using Microsoft.AspNetCore.Authentication;
using SessionPoc.Catalog;
using SessionPoc.Session;

namespace SessionPoc.Legacy;

/// <summary>
/// Changes the signed-in user's portfolio or mode, the naive way: read the user from the claims, replace one value and
/// sign in again with the new principal. That rewrites the whole ticket (every claim, not just the one changed) and
/// restarts the session lifetime. The session key stays, because the cookie handler renews a live session instead of
/// creating one. Callers must be signed in: without a live session SignInAsync would create a new one.
/// </summary>
public sealed class UserSettings(CompanyCatalog catalog)
{
    /// <summary>False, and nothing changes, when the portfolio is not one of the user's own.</summary>
    public async Task<bool> SetPortfolioAsync(HttpContext http, int portfolioId)
    {
        var user = http.User.GetCurrentUser();
        if ((await catalog.GetPortfoliosAsync(user.UserId)).All(p => p.Id != portfolioId))
            return false;

        await http.SignInAsync(SessionDefaults.Scheme, (user with { PortfolioId = portfolioId }).ToPrincipal());
        return true;
    }

    /// <summary>False, and nothing changes, unless mode is exactly "Simple" or "Advanced" (Enum.TryParse would also take "1").</summary>
    public async Task<bool> SetModeAsync(HttpContext http, string? mode)
    {
        if (mode is null || !Enum.GetNames<UserMode>().Contains(mode))
            return false;

        var user = http.User.GetCurrentUser();
        await http.SignInAsync(SessionDefaults.Scheme, (user with { Mode = Enum.Parse<UserMode>(mode) }).ToPrincipal());
        return true;
    }
}
