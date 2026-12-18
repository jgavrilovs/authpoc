using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;
using SessionPoc.Session;
using StackExchange.Redis;

namespace SessionPoc.Legacy.Auth;

/// <summary>
/// Makes sure a session's access token is fresh before Legacy.Mvc proxies a request, with at most one refresh per session
/// at a time. Keycloak's refresh tokens are one-time: if two requests refreshed with the same refresh token, the second
/// would get invalid_grant and the user would be logged out. So:
/// 1. A request that needs a refresh takes the lock auth:tokens-lock:{sessionKey} (SET NX PX, random value).
/// 2. With the lock it reads the tokens again: another request may have refreshed meanwhile. If not, it refreshes,
///    stores the new tokens and releases the lock (compare-and-delete, so it never deletes another request's lock).
/// 3. Without the lock it waits in a short delay loop until the tokens are fresh, the lock is gone (then it tries
///    to take it), or WaitTimeout passes.
/// Token values never go into a log line or an exception message.
/// </summary>
public sealed class TokenRefresher(
    TokenStore store,
    IConnectionMultiplexer redis,
    IOptionsMonitor<OpenIdConnectOptions> oidc,
    TimeProvider time,
    IConfiguration config,
    ILogger<TokenRefresher> logger)
{
    public enum Outcome
    {
        /// <summary>Proxy the request; <see cref="Result.Tokens"/> is null for a session without tokens.</summary>
        Ready,
        /// <summary>The IdP no longer accepts the refresh token: the session must end.</summary>
        InvalidGrant,
        /// <summary>The refresh failed for another reason, or the wait for another request's refresh timed out.</summary>
        Failed,
    }

    public sealed record Result(Outcome Outcome, SessionTokens? Tokens = null);

    public const string LockKeyPrefix = "auth:tokens-lock:";

    /// <summary>The longest a token request may take. The lock lives longer, so it never expires during a refresh.</summary>
    public static readonly TimeSpan RefreshTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan LockLifetime = TimeSpan.FromSeconds(15);
    /// <summary>The longest a request waits for another request's refresh. After that the lock has expired anyway.</summary>
    public static readonly TimeSpan WaitTimeout = LockLifetime;
    private static readonly TimeSpan WaitStep = TimeSpan.FromMilliseconds(50);

    // Deletes the lock only if it still holds this request's value. A request whose lock expired and was taken by
    // another request leaves that request's lock alone.
    private const string ReleaseScript = """
        if redis.call('GET', KEYS[1]) == ARGV[1] then return redis.call('DEL', KEYS[1]) end
        return 0
        """;

    private TimeSpan Skew => config.GetValue("Tokens:RefreshSkew", TimeSpan.FromSeconds(30));

    public static RedisKey LockKeyOf(string sessionKey) => LockKeyPrefix + sessionKey;

    public static Task<bool> TryLockAsync(IDatabase db, string sessionKey, string owner) =>
        db.StringSetAsync(LockKeyOf(sessionKey), owner, LockLifetime, When.NotExists);

    public static async Task<bool> ReleaseLockAsync(IDatabase db, string sessionKey, string owner) =>
        (int)await db.ScriptEvaluateAsync(ReleaseScript, [LockKeyOf(sessionKey)], [owner]) == 1;

    /// <summary>The session's tokens, refreshed first if the access token expires within Tokens:RefreshSkew.</summary>
    /// <param name="scheme">The user's own OIDC scheme ("staff" or "customers"): its client and token endpoint are used.</param>
    public async Task<Result> EnsureFreshAsync(string sessionKey, string scheme, CancellationToken aborted)
    {
        var tokens = await store.ReadAsync(sessionKey);
        if (tokens is null || !NeedsRefresh(tokens))
            return new(Outcome.Ready, tokens);

        var db = redis.GetDatabase();
        var owner = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var waitStarted = time.GetTimestamp();
        while (true)
        {
            if (await TryLockAsync(db, sessionKey, owner))
            {
                try
                {
                    // Another request may have refreshed between our read and our lock.
                    tokens = await store.ReadAsync(sessionKey);
                    if (tokens is null || !NeedsRefresh(tokens))
                        return new(Outcome.Ready, tokens);
                    return await RefreshAsync(sessionKey, scheme, tokens);
                }
                finally
                {
                    await ReleaseLockAsync(db, sessionKey, owner);
                }
            }

            await Task.Delay(WaitStep, time, aborted);
            tokens = await store.ReadAsync(sessionKey);
            if (tokens is null || !NeedsRefresh(tokens))
                return new(Outcome.Ready, tokens);
            if (time.GetElapsedTime(waitStarted) > WaitTimeout)
            {
                logger.LogWarning("Waited {Timeout} for another request's token refresh; giving up.", WaitTimeout);
                return new(Outcome.Failed);
            }
        }
    }

    // A session with no refresh token cannot refresh; its access token is used as it is.
    private bool NeedsRefresh(SessionTokens tokens) =>
        tokens.RefreshToken is not null && tokens.AccessExpiresAt - time.GetUtcNow() <= Skew;

    /// <summary>
    /// Calls the token endpoint with grant_type=refresh_token and stores the answer. Not cancelled when the browser goes
    /// away: the IdP may already have used up the old refresh token, so the new one must still be stored.
    /// </summary>
    private async Task<Result> RefreshAsync(string sessionKey, string scheme, SessionTokens current)
    {
        var options = oidc.Get(scheme);
        using var timeout = new CancellationTokenSource(RefreshTimeout, time);
        try
        {
            var configuration = await options.ConfigurationManager!.GetConfigurationAsync(timeout.Token);
            using var request = new HttpRequestMessage(HttpMethod.Post, configuration.TokenEndpoint)
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "refresh_token",
                    ["refresh_token"] = current.RefreshToken!,
                    ["client_id"] = options.ClientId!,
                    ["client_secret"] = options.ClientSecret!,
                }),
            };
            using var response = await options.Backchannel.SendAsync(request, timeout.Token);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
            var json = body.RootElement;

            if (!response.IsSuccessStatusCode)
            {
                // Only the error code is logged: it is a fixed word such as invalid_grant, never a token.
                var error = json.TryGetProperty("error", out var e) ? e.GetString() : null;
                logger.LogWarning("Token refresh for scheme {Scheme} failed: {Status} {Error}.", scheme, (int)response.StatusCode, error);
                return new(error == "invalid_grant" ? Outcome.InvalidGrant : Outcome.Failed);
            }

            // The IdP may leave out a new refresh or id token: then the current one stays valid and is kept.
            var refreshed = new SessionTokens(
                json.GetProperty("access_token").GetString()!,
                StringOrNull(json, "refresh_token") ?? current.RefreshToken,
                StringOrNull(json, "id_token") ?? current.IdToken,
                time.GetUtcNow().AddSeconds(json.GetProperty("expires_in").GetInt32()));
            // False: the session ended meanwhile (logout). Nothing is written; the request goes on without a token,
            // and Portal.Api, which finds no ticket, answers 401.
            if (!await store.ReplaceAsync(sessionKey, refreshed))
                return new(Outcome.Ready);
            return new(Outcome.Ready, refreshed);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException
                                       or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            // Only the type: a message could in theory quote the response.
            logger.LogWarning("Token refresh for scheme {Scheme} failed: {Error}.", scheme, ex.GetType().Name);
            return new(Outcome.Failed);
        }
    }

    private static string? StringOrNull(JsonElement json, string name) =>
        json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
