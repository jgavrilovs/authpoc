using Microsoft.AspNetCore.Authentication;
using StackExchange.Redis;

namespace SessionPoc.Session;

/// <summary>
/// What the page may show about the session. KeyPrefix is only the first 6 characters of the key, never the whole key.
/// TokenExpiresAt is when the access token expires, null for a session without tokens; never a token itself.
/// </summary>
public sealed record SessionInfo(string KeyPrefix, DateTimeOffset RenewedAt, DateTimeOffset ExpiresAt, DateTimeOffset? TokenExpiresAt)
{
    public static async Task<SessionInfo> ReadAsync(AuthenticationProperties properties, IConnectionMultiplexer redis)
    {
        var key = KeyOf(properties);
        return new(
            key[..6],
            properties.IssuedUtc ?? throw new InvalidOperationException("The ticket has no IssuedUtc."),
            properties.ExpiresUtc ?? throw new InvalidOperationException("The ticket has no ExpiresUtc."),
            await new TokenStore(redis).ReadAccessExpiresAtAsync(key));
    }

    /// <summary>The session key, from the ticket property the session store sets.</summary>
    public static string KeyOf(AuthenticationProperties properties) =>
        properties.GetString(SessionDefaults.SessionKeyItem) ?? throw new InvalidOperationException(
            $"The ticket has no '{SessionDefaults.SessionKeyItem}' item, so it did not come from the session store.");
}
