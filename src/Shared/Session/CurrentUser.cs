using System.Security.Claims;

namespace SessionPoc.Session;

public static class PortalClaims
{
    /// <summary>
    /// "sub", because antiforgery ties its tokens to the user by a "sub" (or NameIdentifier) claim and otherwise
    /// hashes every claim, which would void open forms in other tabs whenever a claim in the ticket changes.
    /// </summary>
    public const string UserId = "sub";
    public const string Name = "name";
    public const string Idp = "idp";
}

/// <summary>
/// Who the signed-in user is, as both apps see it: the identity claims Legacy.Mvc puts in the ticket at login.
/// Portfolio and mode are settings, read through IUserSettings.
/// </summary>
public sealed record CurrentUser(string UserId, string Name, string Idp)
{
    /// <summary>The principal for the ticket: the identity claims, then the claims the settings storage asked for at login.</summary>
    public ClaimsPrincipal ToPrincipal(IEnumerable<Claim> settingsClaims) => new(new ClaimsIdentity(
    [
        new Claim(PortalClaims.UserId, UserId),
        new Claim(PortalClaims.Name, Name),
        new Claim(PortalClaims.Idp, Idp),
        .. settingsClaims,
    ], SessionDefaults.Scheme, PortalClaims.Name, roleType: null));
}

public static class CurrentUserExtensions
{
    public static CurrentUser GetCurrentUser(this ClaimsPrincipal principal)
    {
        string Required(string type) => principal.FindFirstValue(type)
            ?? throw new InvalidOperationException($"The session has no '{type}' claim.");

        return new CurrentUser(Required(PortalClaims.UserId), Required(PortalClaims.Name), Required(PortalClaims.Idp));
    }
}
