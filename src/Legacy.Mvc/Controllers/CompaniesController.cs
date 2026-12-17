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

[Authorize]
public sealed class CompaniesController(CompanyCatalog catalog) : Controller
{
    public const int MaxSuggestionLength = 200;

    [HttpGet("/companies")]
    public Task<IActionResult> Index(string? q, bool sent = false) => PageAsync(q, sent: sent);

    [HttpPost("/suggestions")]
    public async Task<IActionResult> Suggest(string? body)
    {
        body = body?.Trim();
        if (string.IsNullOrEmpty(body))
            return await PageAsync(null, body, "Write a suggestion before sending it.");
        if (body.Length > MaxSuggestionLength)
            return await PageAsync(null, body, $"Keep the suggestion to {MaxSuggestionLength} characters or fewer. This one has {body.Length}.");

        await catalog.AddSuggestionAsync(User.GetCurrentUser().UserId, body);
        return LocalRedirect("/companies?sent=true");
    }

    private async Task<IActionResult> PageAsync(string? q, string? suggestion = null, string? error = null, bool sent = false)
    {
        var user = User.GetCurrentUser();
        var portfolio = (await catalog.GetPortfoliosAsync(user.UserId)).FirstOrDefault(p => p.Id == user.PortfolioId);
        if (portfolio is null)
            return StatusCode(StatusCodes.Status403Forbidden);

        var companies = await catalog.SearchAsync(portfolio.Id, q);
        return View("Index", new CompaniesPage(user, portfolio, q, companies, suggestion, error, sent));
    }
}
