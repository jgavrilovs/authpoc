using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.WebUtilities;
using StackExchange.Redis;

namespace SessionPoc.Session;

/// <summary>
/// Keeps the serialised ticket in Redis under a random key; the cookie holds only that key.
/// Store and renew are plain overwrites with no version check, which is what lets a later stage show a lost update.
/// StoreAsync and RenewAsync throw for a ticket with no ExpiresUtc: it would have no TTL. A ticket already expired by the
/// injected clock is not written (Redis rejects a non-positive TTL), so it reads back as "no session".
/// The session's tokens (TokenStore) share its fate: renewal gives them the ticket's new TTL, removal deletes them too,
/// so logout, an expired ticket and a second login all take the tokens with them.
/// The CancellationToken and HttpContext overloads of ITicketStore default to these methods, so they are not repeated.
/// </summary>
public sealed class RedisTicketStore(IConnectionMultiplexer redis, TimeProvider time) : ITicketStore
{
    private readonly TokenStore _tokens = new(redis);

    public async Task<string> StoreAsync(AuthenticationTicket ticket)
    {
        var key = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        await WriteAsync(key, ticket, When.Always);
        return key;
    }

    public async Task RenewAsync(string key, AuthenticationTicket ticket)
    {
        // When.Exists: a late renewal must not bring back a session that was logged out meanwhile.
        // Extending a token key that is gone does nothing, so the same holds for the tokens.
        if (await WriteAsync(key, ticket, When.Exists) is { } ttl)
            await _tokens.ExtendAsync(key, ttl);
    }

    public async Task<AuthenticationTicket?> RetrieveAsync(string key)
    {
        byte[]? bytes = await redis.GetDatabase().StringGetAsync(SessionDefaults.TicketKeyPrefix + key);
        return bytes is null ? null : TicketSerializer.Default.Deserialize(bytes);
    }

    public async Task RemoveAsync(string key)
    {
        await redis.GetDatabase().KeyDeleteAsync(SessionDefaults.TicketKeyPrefix + key);
        await _tokens.RemoveAsync(key);
    }

    /// <summary>Returns the TTL it wrote with, or null if the ticket had already expired and was not written.</summary>
    private async Task<TimeSpan?> WriteAsync(string key, AuthenticationTicket ticket, When when)
    {
        if (ticket.Properties.ExpiresUtc is not { } expires)
            throw new InvalidOperationException("A ticket without ExpiresUtc cannot be stored: it would have no TTL.");
        ticket.Properties.Items[SessionDefaults.SessionKeyItem] = key;

        var ttl = expires - time.GetUtcNow();
        if (ttl <= TimeSpan.Zero)
            return null;

        await redis.GetDatabase().StringSetAsync(
            SessionDefaults.TicketKeyPrefix + key, TicketSerializer.Default.Serialize(ticket), ttl, when);
        return ttl;
    }
}
