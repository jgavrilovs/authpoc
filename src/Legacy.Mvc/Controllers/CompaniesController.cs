using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SessionPoc.Catalog;
using SessionPoc.Session;

namespace SessionPoc.Legacy.Controllers;

public sealed record CompaniesPage(
    CurrentUser User,
    Portfolio Portfolio,
    string? Query,
    IReadOnlyList<Company> Companies,
    string? Suggestion = null,
    string? SuggestionError = null,
    bool SuggestionSent = false);

// Signed out: the cookie handler redirects to the sign-in choice. Signed in with a portfolio that is not the user's own
// (OwnPortfolio policy): 403 with a normal page, checked here because an authorization failure has no view to render.
[Authorize]
public sealed class CompaniesController(CompanyCatalog catalog, IAuthorizationService authorization) : Controller
{
    public const int MaxSuggestionLength = 200;

    [HttpGet("/companies")]
    public async Task<IActionResult> Index(string? q, bool sent = false) =>
        await ForbiddenPageAsync() ?? await PageAsync(q, sent: sent);

    [HttpPost("/suggestions")]
    public async Task<IActionResult> Suggest(string? body)
    {
        if (await ForbiddenPageAsync() is { } forbidden)
            return forbidden;

        body = body?.Trim();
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

    private async Task<IActionResult> PageAsync(string? q, string? suggestion = null, string? error = null, bool sent = false)
    {
        var portfolio = OwnPortfolio.Get(HttpContext);
        var companies = await catalog.SearchAsync(portfolio.Id, q);
        return View("Index", new CompaniesPage(User.GetCurrentUser(), portfolio, q, companies, suggestion, error, sent));
    }
}
