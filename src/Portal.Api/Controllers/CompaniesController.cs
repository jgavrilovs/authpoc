using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SessionPoc.Catalog;
using SessionPoc.Session;

namespace SessionPoc.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/companies")]
public sealed class CompaniesController(CompanyCatalog catalog) : ControllerBase
{
    /// <summary>Only the portfolio in the user's own claims is searched; the request cannot name another.</summary>
    [HttpGet]
    public async Task<IReadOnlyList<Company>> Search([FromQuery] string? q) =>
        await catalog.SearchAsync(User.GetCurrentUser().PortfolioId, q);
}
