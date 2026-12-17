using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SessionPoc.Catalog;
using SessionPoc.Session;

namespace SessionPoc.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/me")]
public sealed class MeController(CompanyCatalog catalog) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get()
    {
        var user = User.GetCurrentUser();
        var portfolio = (await catalog.GetPortfoliosAsync(user.UserId)).FirstOrDefault(p => p.Id == user.PortfolioId);
        if (portfolio is null)
            return Forbid();

        var auth = await HttpContext.AuthenticateAsync();
        return Ok(new
        {
            user.Name,
            user.Idp,
            Portfolio = portfolio,
            user.Mode,
            Session = SessionInfo.From(auth.Properties!),
        });
    }
}
