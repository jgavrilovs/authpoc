using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SessionPoc.Catalog;

namespace SessionPoc.Api.Controllers;

/// <summary>The results with the portfolio they came from, so a page can label them correctly.</summary>
public sealed record CompanySearch(Portfolio Portfolio, IReadOnlyList<Company> Companies);

[ApiController]
[Authorize(Policy = OwnPortfolio.PolicyName)]
[Route("api/companies")]
public sealed class CompaniesController(CompanyCatalog catalog) : ControllerBase
{
    /// <summary>
    /// Only the portfolio in the user's settings is searched; the request cannot name another. A request that sends
    /// the portfolio its page shows (X-Portfolio-Id) gets 409 when that is no longer the current one.
    /// </summary>
    [HttpGet]
    [RenderedPortfolioGuard]
    public async Task<CompanySearch> Search([FromQuery] string? q)
    {
        var portfolio = OwnPortfolio.Get(HttpContext);
        return new CompanySearch(portfolio, await catalog.SearchAsync(portfolio.Id, q));
    }
}
