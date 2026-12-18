using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SessionPoc.Catalog;
using SessionPoc.Session;
using SessionPoc.Settings;
using StackExchange.Redis;

namespace SessionPoc.Api.Controllers;

[ApiController]
[Authorize(Policy = OwnPortfolio.PolicyName)]
[Route("api/me")]
public sealed class MeController(IUserSettings userSettings, IConnectionMultiplexer redis) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get()
    {
        var user = User.GetCurrentUser();
        // The OwnPortfolio policy has succeeded, so the user has settings.
        var settings = (await userSettings.GetAsync())!;
        var auth = await HttpContext.AuthenticateAsync();
        return Ok(new
        {
            user.Name,
            user.Idp,
            Portfolio = OwnPortfolio.Get(HttpContext),
            Portfolios = OwnPortfolio.GetAll(HttpContext),
            settings.Mode,
            SettingsVersion = settings.Version,
            Session = await SessionInfo.ReadAsync(auth.Properties!, redis),
        });
    }
}
