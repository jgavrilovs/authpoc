using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SessionPoc.Catalog;
using SessionPoc.Session;
using SessionPoc.Settings;

namespace SessionPoc.Legacy.Controllers;

public sealed record CompaniesPage(
    UserMode Mode,
    Portfolio Portfolio,
    IReadOnlyList<Portfolio> Portfolios,
    string? Query,
    IReadOnlyList<Company> Companies,
    string? Suggestion = null,
    string? SuggestionError = null,
    bool SuggestionSent = false,
    bool PortfolioChanged = false);

// Signed out: the cookie handler redirects to the sign-in choice. Signed in with a portfolio that is not the user's own:
// 403 with a normal page. Every action runs the OwnPortfolio policy itself (ForbiddenPageAsync) instead of using it as
// an [Authorize] attribute, because an authorization failure has no view to render.
[Authorize]
public sealed class CompaniesController(CompanyCatalog catalog, IAuthorizationService authorization, IUserSettings userSettings) : Controller
{
    public const int MaxSuggestionLength = 200;

    /// <summary>
    /// The search form sends the portfolio id the page was rendered with. When another tab has changed the portfolio
    /// since, the guard records it, and the page shows the current portfolio with a notice.
    /// </summary>
    [HttpGet("/companies")]
    [RenderedPortfolioGuard]
    public async Task<IActionResult> Index(string? q, bool sent = false)
    {
        if (await ForbiddenPageAsync() is { } forbidden)
            return forbidden;

        return await PageAsync(q, sent: sent, portfolioChanged: RenderedPortfolioGuard.PortfolioChanged(HttpContext));
    }

    [HttpPost("/suggestions")]
    public async Task<IActionResult> Suggest(string? body)
    {
        if (await ForbiddenPageAsync() is { } forbidden)
            return forbidden;

        // The browser's maxlength counts a line break as one character, but the form sends it as CRLF.
        body = body?.Replace("\r\n", "\n").Trim();
        if (string.IsNullOrEmpty(body))
            return await PageAsync(null, body, "Write a suggestion before sending it.");
        if (body.Length > MaxSuggestionLength)
            return await PageAsync(null, body, $"Keep the suggestion to {MaxSuggestionLength} characters or fewer. This one has {body.Length}.");

        await catalog.AddSuggestionAsync(User.GetCurrentUser().UserId, body);
        return LocalRedirect("/companies?sent=true");
    }

    private async Task<ViewResult?> ForbiddenPageAsync()
    {
        if ((await authorization.AuthorizeAsync(User, HttpContext, OwnPortfolio.PolicyName)).Succeeded)
            return null;

        Response.StatusCode = StatusCodes.Status403Forbidden;
        return View("Forbidden");
    }

    private async Task<IActionResult> PageAsync(
        string? q, string? suggestion = null, string? error = null, bool sent = false, bool portfolioChanged = false)
    {
        var portfolio = OwnPortfolio.Get(HttpContext);
        var companies = await catalog.SearchAsync(portfolio.Id, q);
        // The OwnPortfolio policy has succeeded, so the user has settings.
        var mode = (await userSettings.GetAsync())!.Mode;
        return View("Index", new CompaniesPage(mode, portfolio, OwnPortfolio.GetAll(HttpContext), q, companies, suggestion, error, sent, portfolioChanged));
    }
}
