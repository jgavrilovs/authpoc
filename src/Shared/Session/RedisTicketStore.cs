using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.WebUtilities;
using StackExchange.Redis;

namespace SessionPoc.Session;

/// <summary>
/// Keeps the serialised ticket in Redis under a random key; the cookie holds only that key.
/// Store and renew are plain overwrites with no version check, which is what lets a later stage show a lost update.
/// StoreAsync throws for a ticket with no ExpiresUtc. A ticket already expired by the injected clock is not written
/// (Redis rejects a non-positive TTL), so it reads back as "no session"; RenewAsync does the same for both cases.
/// The CancellationToken and HttpContext overloads of ITicketStore default to these methods, so they are not repeated.
/// </summary>
public sealed class RedisTicketStore(IConnectionMultiplexer redis, TimeProvider time) : ITicketStore
{
    public async Task<string> StoreAsync(AuthenticationTicket ticket)
    {
        if (ticket.Properties.ExpiresUtc is null)
            throw new InvalidOperationException("A ticket without ExpiresUtc cannot be stored: it would have no TTL.");
        var key = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        await WriteAsync(key, ticket, When.Always);
        return key;
    }

    public Task RenewAsync(string key, AuthenticationTicket ticket) =>
        // When.Exists: a late renewal must not bring back a session that was logged out meanwhile.
        WriteAsync(key, ticket, When.Exists);

    public async Task<AuthenticationTicket?> RetrieveAsync(string key)
    {
        byte[]? bytes = await redis.GetDatabase().StringGetAsync(SessionDefaults.TicketKeyPrefix + key);
        return bytes is null ? null : TicketSerializer.Default.Deserialize(bytes);
    }

    public Task RemoveAsync(string key) =>
        redis.GetDatabase().KeyDeleteAsync(SessionDefaults.TicketKeyPrefix + key);

    private async Task WriteAsync(string key, AuthenticationTicket ticket, When when)
    {
        ticket.Properties.Items[SessionDefaults.SessionKeyItem] = key;

        if (ticket.Properties.ExpiresUtc is not { } expires)
            return;
        var ttl = expires - time.GetUtcNow();
        if (ttl <= TimeSpan.Zero)
            return;

        await redis.GetDatabase().StringSetAsync(
            SessionDefaults.TicketKeyPrefix + key, TicketSerializer.Default.Serialize(ticket), ttl, when);
    }
}
