using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SessionPoc.Catalog;
using SessionPoc.Settings;

namespace SessionPoc.Legacy.Controllers;

public sealed record PortfolioChange(int PortfolioId);

public sealed record ModeChange(string? Mode);

internal static class ModeName
{
    /// <summary>True only for exactly "Simple" or "Advanced" (Enum.TryParse would also take "1" or "advanced").</summary>
    public static bool TryParse(string? name, out UserMode mode)
    {
        mode = default;
        return name is not null && Enum.GetNames<UserMode>().Contains(name) && Enum.TryParse(name, out mode);
    }
}

// Signed in is required, but not the OwnPortfolio policy: switching is the way out when the current portfolio is no
// longer the user's. The form posts are checked by the global antiforgery filter.
[Authorize]
public sealed class SettingsController(IUserSettings settings) : Controller
{
    [HttpPost("/settings/portfolio")]
    public async Task<IActionResult> PortfolioForm([FromForm] int portfolioId) =>
        await settings.SetPortfolioAsync(portfolioId) is not null ? LocalRedirect("/companies") : BadRequest();

    [HttpPost("/settings/mode")]
    public async Task<IActionResult> ModeForm([FromForm] string? mode) =>
        ModeName.TryParse(mode, out var parsed) && await settings.SetModeAsync(parsed) is not null
            ? LocalRedirect("/companies")
            : BadRequest();
}

// The SPA's calls, answered here instead of by the /api/* proxy route (a literal route beats the catch-all). They carry
// no antiforgery token. Their protection is the X-Portal-Csrf header, checked in Program.cs for every /api/* path. A
// cross-site HTML form cannot set a custom header, and a cross-site script that sets one makes the browser ask first
// with a CORS preflight; no CORS policy allows it, so the browser never sends the request (MDN, "Cross-Origin Resource
// Sharing (CORS)", simple requests).
[ApiController]
[Authorize]
[IgnoreAntiforgeryToken]
[Route("api/me/settings")]
public sealed class SettingsApiController(IUserSettings settings) : ControllerBase
{
    [HttpPut("portfolio")]
    public async Task<IActionResult> Portfolio(PortfolioChange change) =>
        await settings.SetPortfolioAsync(change.PortfolioId) is not null ? NoContent() : BadRequest();

    // Unlike a portfolio switch (the way out), a mode change needs a current portfolio that is still the user's own.
    [HttpPut("mode")]
    [Authorize(Policy = OwnPortfolio.PolicyName)]
    public async Task<IActionResult> Mode(ModeChange change) =>
        ModeName.TryParse(change.Mode, out var parsed) && await settings.SetModeAsync(parsed) is not null
            ? NoContent()
            : BadRequest();
}
