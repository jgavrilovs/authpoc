using System.Security.Claims;

namespace SessionPoc.Session;

public enum UserMode { Simple, Advanced }

public static class PortalClaims
{
    /// <summary>
    /// "sub", because antiforgery ties its tokens to the user by a "sub" (or NameIdentifier) claim and otherwise
    /// hashes every claim, which would void open forms in other tabs whenever portfolio or mode changes.
    /// </summary>
    public const string UserId = "sub";
    public const string Name = "name";
    public const string Idp = "idp";
    public const string PortfolioId = "portfolio_id";
    public const string Mode = "mode";
}

/// <summary>The signed-in user as both apps see it: the claims Legacy.Mvc puts in the ticket at login.</summary>
public sealed record CurrentUser(string UserId, string Name, string Idp, int PortfolioId, UserMode Mode)
{
    public ClaimsPrincipal ToPrincipal() => new(new ClaimsIdentity(
    [
        new Claim(PortalClaims.UserId, UserId),
        new Claim(PortalClaims.Name, Name),
        new Claim(PortalClaims.Idp, Idp),
        new Claim(PortalClaims.PortfolioId, PortfolioId.ToString()),
        new Claim(PortalClaims.Mode, Mode.ToString()),
    ], SessionDefaults.Scheme, PortalClaims.Name, roleType: null));
}

public static class CurrentUserExtensions
{
    public static CurrentUser GetCurrentUser(this ClaimsPrincipal principal)
    {
        string Required(string type) => principal.FindFirstValue(type)
            ?? throw new InvalidOperationException($"The session has no '{type}' claim.");

        return new CurrentUser(
            Required(PortalClaims.UserId),
            Required(PortalClaims.Name),
            Required(PortalClaims.Idp),
            int.Parse(Required(PortalClaims.PortfolioId)),
            Enum.Parse<UserMode>(Required(PortalClaims.Mode)));
    }
}
