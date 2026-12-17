using Microsoft.AspNetCore.Authentication;

namespace SessionPoc.Session;

/// <summary>What the page may show about the session. KeyPrefix is only the first 6 characters of the key, never the whole key.</summary>
public sealed record SessionInfo(string KeyPrefix, DateTimeOffset RenewedAt, DateTimeOffset ExpiresAt)
{
    public static SessionInfo From(AuthenticationProperties properties)
    {
        var key = properties.GetString(SessionDefaults.SessionKeyItem) ?? throw new InvalidOperationException(
            $"The ticket has no '{SessionDefaults.SessionKeyItem}' item, so it did not come from the session store.");
        return new(
            key[..6],
            properties.IssuedUtc ?? throw new InvalidOperationException("The ticket has no IssuedUtc."),
            properties.ExpiresUtc ?? throw new InvalidOperationException("The ticket has no ExpiresUtc."));
    }
}
