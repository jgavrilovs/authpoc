using System.Globalization;
using StackExchange.Redis;

namespace SessionPoc.Session;

/// <summary>The tokens from the user's IdP. Kept only in Redis: never in the ticket, the cookie, a log line or a page.</summary>
public sealed record SessionTokens(string AccessToken, string? RefreshToken, string? IdToken, DateTimeOffset AccessExpiresAt);

/// <summary>
/// Keeps a session's tokens in a Redis hash under auth:tokens:{sessionKey}, one field per token, beside the ticket.
/// The key lives and dies with the ticket: RedisTicketStore extends it on renewal and removes it with the session.
/// Only Legacy.Mvc writes here. Portal.Api reads only when the access token expires (ReadAccessExpiresAtAsync).
/// </summary>
public sealed class TokenStore(IConnectionMultiplexer redis)
{
    private const string AccessField = "access_token";
    private const string RefreshField = "refresh_token";
    private const string IdField = "id_token";
    private const string ExpiresField = "access_expires_at";

    // Replaces all fields of a hash in one step. Replace (ARGV[1] = 0) writes only if the key exists; HSET and HDEL
    // keep a key's TTL. Create (ARGV[1] = 1) writes a new key with the TTL in ARGV[2] (ms).
    // The fields follow as name/value pairs from ARGV[3]; an empty value deletes the field.
    private const string WriteScript = """
        local create = ARGV[1] == '1'
        if not create and redis.call('EXISTS', KEYS[1]) == 0 then return 0 end
        if create then redis.call('DEL', KEYS[1]) end
        for i = 3, #ARGV, 2 do
            if ARGV[i + 1] == '' then redis.call('HDEL', KEYS[1], ARGV[i])
            else redis.call('HSET', KEYS[1], ARGV[i], ARGV[i + 1]) end
        end
        if create then redis.call('PEXPIRE', KEYS[1], ARGV[2]) end
        return 1
        """;

    public static RedisKey KeyOf(string sessionKey) => SessionDefaults.TokenKeyPrefix + sessionKey;

    public async Task<SessionTokens?> ReadAsync(string sessionKey)
    {
        var fields = (await redis.GetDatabase().HashGetAllAsync(KeyOf(sessionKey))).ToDictionary();
        if (!fields.TryGetValue(AccessField, out var access) || !fields.TryGetValue(ExpiresField, out var expires))
            return null;
        return new SessionTokens(
            access!,
            fields.GetValueOrDefault(RefreshField),
            fields.GetValueOrDefault(IdField),
            ParseTime(expires!));
    }

    /// <summary>Only when the access token expires, so a reader that may show nothing else never loads the tokens.</summary>
    public async Task<DateTimeOffset?> ReadAccessExpiresAtAsync(string sessionKey)
    {
        var expires = await redis.GetDatabase().HashGetAsync(KeyOf(sessionKey), ExpiresField);
        return expires.IsNull ? null : ParseTime(expires!);
    }

    /// <summary>Writes the tokens of a new session, replacing anything under that key, with the ticket's TTL.</summary>
    public Task CreateAsync(string sessionKey, SessionTokens tokens, TimeSpan ttl) =>
        WriteAsync(sessionKey, tokens, create: true, ttl);

    /// <summary>Writes new tokens only if the key still exists, and keeps its TTL. Returns false if the session is gone.</summary>
    public Task<bool> ReplaceAsync(string sessionKey, SessionTokens tokens) =>
        WriteAsync(sessionKey, tokens, create: false, TimeSpan.Zero);

    public Task ExtendAsync(string sessionKey, TimeSpan ttl) =>
        redis.GetDatabase().KeyExpireAsync(KeyOf(sessionKey), ttl);

    public Task RemoveAsync(string sessionKey) =>
        redis.GetDatabase().KeyDeleteAsync(KeyOf(sessionKey));

    private async Task<bool> WriteAsync(string sessionKey, SessionTokens tokens, bool create, TimeSpan ttl)
    {
        RedisValue[] args =
        [
            create ? "1" : "0", (long)ttl.TotalMilliseconds,
            AccessField, tokens.AccessToken,
            RefreshField, tokens.RefreshToken ?? "",
            IdField, tokens.IdToken ?? "",
            ExpiresField, tokens.AccessExpiresAt.ToString("O", CultureInfo.InvariantCulture),
        ];
        var written = await redis.GetDatabase().ScriptEvaluateAsync(WriteScript, [KeyOf(sessionKey)], args);
        return (int)written == 1;
    }

    private static DateTimeOffset ParseTime(string value) =>
        DateTimeOffset.ParseExact(value, "O", CultureInfo.InvariantCulture);
}
