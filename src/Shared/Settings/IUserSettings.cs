using System.Security.Claims;

namespace SessionPoc.Settings;

public enum UserMode { Simple, Advanced }

/// <summary>The signed-in user's settings. <paramref name="Version"/> is always 0 in Ticket storage.</summary>
public sealed record UserSettings(int PortfolioId, UserMode Mode, int Version);

/// <summary>
/// The signed-in user's portfolio and mode, the only way both apps read them. Scoped: one instance per request.
/// Settings:Storage picks the implementation (see <see cref="UserSettingsServiceCollectionExtensions"/>).
/// </summary>
public interface IUserSettings
{
    /// <summary>Loaded at most once per request, then the same instance is returned. Null when the store has none for this user.</summary>
    ValueTask<UserSettings?> GetAsync();

    /// <summary>The settings after the change. Null, and nothing changes, when the portfolio is not one of the user's own.</summary>
    Task<UserSettings?> SetPortfolioAsync(int portfolioId);

    /// <summary>The settings after the change.</summary>
    Task<UserSettings?> SetModeAsync(UserMode mode);

    /// <summary>Called once at login, before the sign-in. Returns the claims the ticket must carry for this storage.</summary>
    Task<IReadOnlyList<Claim>> CreateAtLoginAsync(string userId, int firstPortfolioId);
}
