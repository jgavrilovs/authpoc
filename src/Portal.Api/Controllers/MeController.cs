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
    /// <summary>Who is signed in, and the session. The settings are at <see cref="Settings"/>.</summary>
    [HttpGet]
    public async Task<IActionResult> Get()
    {
        var user = User.GetCurrentUser();
        var auth = await HttpContext.AuthenticateAsync();
        return Ok(new { user.Name, user.Idp, Session = await SessionInfo.ReadAsync(auth.Properties!, redis) });
    }

    /// <summary>The settings, read only. The SPA loads them on every boot. Version is 0 in Ticket storage.</summary>
    [HttpGet("settings")]
    public async Task<IActionResult> Settings()
    {
        // The OwnPortfolio policy has succeeded, so the user has settings.
        var settings = (await userSettings.GetAsync())!;
        return Ok(new
        {
            Portfolio = OwnPortfolio.Get(HttpContext),
            Portfolios = OwnPortfolio.GetAll(HttpContext),
            settings.Mode,
            settings.Version,
        });
    }
}
