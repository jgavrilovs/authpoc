using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using SessionPoc.Catalog;
using SessionPoc.Session;

namespace SessionPoc.Settings;

/// <summary>
/// Settings kept as claims in the ticket, the Stage 2 way, kept to show the lost update. A change reads the user from
/// the claims, replaces one value and signs in again with the new principal. That rewrites the whole ticket (every
/// claim, not just the one changed) and restarts the session lifetime. The session key stays, because the cookie
/// handler renews a live session instead of creating one. Callers of a change must be signed in: without a live
/// session SignInAsync would create a new one.
/// </summary>
public sealed class TicketUserSettings(IHttpContextAccessor accessor, CompanyCatalog catalog) : IUserSettings
{
    public const string PortfolioClaim = "portfolio_id";
    public const string ModeClaim = "mode";

    private bool _loaded;
    private UserSettings? _settings;

    private HttpContext Http => accessor.HttpContext
        ?? throw new InvalidOperationException("TicketUserSettings is used outside an HTTP request.");

    /// <summary>The settings in a principal's claims, or null when it has none. Version is always 0.</summary>
    public static UserSettings? FromClaims(ClaimsPrincipal principal) =>
        principal.FindFirstValue(PortfolioClaim) is { } portfolioId && principal.FindFirstValue(ModeClaim) is { } mode
            ? new UserSettings(int.Parse(portfolioId), Enum.Parse<UserMode>(mode), Version: 0)
            : null;

    private static IReadOnlyList<Claim> ToClaims(UserSettings settings) =>
    [
        new Claim(PortfolioClaim, settings.PortfolioId.ToString()),
        new Claim(ModeClaim, settings.Mode.ToString()),
    ];

    public ValueTask<UserSettings?> GetAsync()
    {
        if (!_loaded)
        {
            _settings = FromClaims(Http.User);
            _loaded = true;
        }
        return ValueTask.FromResult(_settings);
    }

    public async Task<UserSettings?> SetPortfolioAsync(int portfolioId)
    {
        var user = Http.User.GetCurrentUser();
        if ((await catalog.GetPortfoliosAsync(user.UserId)).All(p => p.Id != portfolioId))
            return null;

        return await SignInAsync(user, settings => settings with { PortfolioId = portfolioId });
    }

    public Task<UserSettings?> SetModeAsync(UserMode mode) =>
        SignInAsync(Http.User.GetCurrentUser(), settings => settings with { Mode = mode });

    public Task<IReadOnlyList<Claim>> CreateAtLoginAsync(string userId, int firstPortfolioId) =>
        Task.FromResult(ToClaims(new UserSettings(firstPortfolioId, UserMode.Simple, Version: 0)));

    private async Task<UserSettings?> SignInAsync(CurrentUser user, Func<UserSettings, UserSettings> change)
    {
        if (await GetAsync() is not { } current)
            return null;

        var changed = change(current);
        await Http.SignInAsync(SessionDefaults.Scheme, user.ToPrincipal(ToClaims(changed)));
        _settings = changed;
        return changed;
    }
}
