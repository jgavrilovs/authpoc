using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SessionPoc.Catalog;
using SessionPoc.Session;

namespace SessionPoc.Api.Controllers;

[ApiController]
[Authorize(Policy = OwnPortfolio.PolicyName)]
[Route("api/me")]
public sealed class MeController : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get()
    {
        var user = User.GetCurrentUser();
        var auth = await HttpContext.AuthenticateAsync();
        return Ok(new
        {
            user.Name,
            user.Idp,
            Portfolio = OwnPortfolio.Get(HttpContext),
            Portfolios = OwnPortfolio.GetAll(HttpContext),
            user.Mode,
            Session = SessionInfo.From(auth.Properties!),
        });
    }
}
