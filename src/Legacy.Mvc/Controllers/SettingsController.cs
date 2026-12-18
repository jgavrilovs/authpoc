using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace SessionPoc.Legacy.Controllers;

public sealed record PortfolioChange(int PortfolioId);

public sealed record ModeChange(string? Mode);

// Signed in is required, but not the OwnPortfolio policy: switching is the way out when the current portfolio is no
// longer the user's. The form posts are checked by the global antiforgery filter.
[Authorize]
public sealed class SettingsController(UserSettings settings) : Controller
{
    [HttpPost("/settings/portfolio")]
    public async Task<IActionResult> PortfolioForm([FromForm] int portfolioId) =>
        await settings.SetPortfolioAsync(HttpContext, portfolioId) ? LocalRedirect("/companies") : BadRequest();

    [HttpPost("/settings/mode")]
    public async Task<IActionResult> ModeForm([FromForm] string? mode) =>
        await settings.SetModeAsync(HttpContext, mode) ? LocalRedirect("/companies") : BadRequest();
}

// The SPA's calls, answered here instead of by the /api/* proxy route (a literal route beats the catch-all). They carry
// no antiforgery token: the SPA has none until Stage 6 adds a required header. Until then the cookie's SameSite=Lax
// protects them: a browser does not send it on a cross-site PUT.
[ApiController]
[Authorize]
[IgnoreAntiforgeryToken]
[Route("api/me/settings")]
public sealed class SettingsApiController(UserSettings settings) : ControllerBase
{
    [HttpPut("portfolio")]
    public async Task<IActionResult> Portfolio(PortfolioChange change) =>
        await settings.SetPortfolioAsync(HttpContext, change.PortfolioId) ? NoContent() : BadRequest();

    [HttpPut("mode")]
    public async Task<IActionResult> Mode(ModeChange change) =>
        await settings.SetModeAsync(HttpContext, change.Mode) ? NoContent() : BadRequest();
}
