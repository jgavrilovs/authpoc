using StackExchange.Redis;

namespace SessionPoc.Settings;

/// <summary>
/// The Redis copy of a user's settings: hash user-settings:{userId} with the fields portfolioId, mode and version, and
/// a time to live. Postgres holds the truth; this is only a cache. The one Lua script below is the only code that
/// writes the key. It writes a full snapshot, and only when the key is absent or the incoming version is greater, so a
/// slow reader that offers an old row cannot replace a newer one.
/// </summary>
public sealed class SettingsCache(IConnectionMultiplexer redis, TimeSpan ttl)
{
    public const string KeyPrefix = "user-settings:";

    // KEYS[1]: the hash. ARGV: portfolioId, mode, version, time to live in milliseconds.
    // HGET on a missing key or field returns false in Lua (https://redis.io/docs/latest/develop/programmability/lua-api/).
    // Redis runs a script atomically: no other command runs between the HGET and the HSET.
    private const string WriteIfNewerScript =
        """
        local current = redis.call('HGET', KEYS[1], 'version')
        if current and tonumber(current) >= tonumber(ARGV[3]) then
            return 0
        end
        redis.call('HSET', KEYS[1], 'portfolioId', ARGV[1], 'mode', ARGV[2], 'version', ARGV[3])
        redis.call('PEXPIRE', KEYS[1], ARGV[4])
        return 1
        """;

    public static string KeyOf(string userId) => KeyPrefix + userId;

    /// <summary>The cached settings, or null when the key is missing (never cached, or expired).</summary>
    public async Task<UserSettings?> ReadAsync(string userId)
    {
        var fields = (await redis.GetDatabase().HashGetAllAsync(KeyOf(userId))).ToDictionary(e => (string)e.Name!, e => e.Value);
        if (fields.Count == 0)
            return null;
        return new UserSettings((int)fields["portfolioId"], Enum.Parse<UserMode>((string)fields["mode"]!), (int)fields["version"]);
    }

    /// <summary>Writes the settings and sets the time to live if the key is absent or holds a lower version. True if it wrote.</summary>
    public async Task<bool> WriteIfNewerAsync(string userId, UserSettings settings)
    {
        // ScriptEvaluateAsync passes keys as KEYS[...] and values as ARGV[...], as EVAL does.
        var result = await redis.GetDatabase().ScriptEvaluateAsync(WriteIfNewerScript,
            [KeyOf(userId)],
            [settings.PortfolioId, settings.Mode.ToString(), settings.Version, (long)ttl.TotalMilliseconds]);
        return (int)result == 1;
    }
}
