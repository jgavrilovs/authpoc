using System.Collections.Concurrent;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using IServer = Microsoft.AspNetCore.Hosting.Server.IServer;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SessionPoc.Legacy.Auth;
using SessionPoc.Session;
using SessionPoc.Tests.Support;
using StackExchange.Redis;

namespace SessionPoc.Tests;

/// <summary>Before proxying, Legacy.Mvc refreshes an expiring access token, at most once per session at a time.</summary>
[Collection(InfraCollection.Name)]
public sealed class TokenRefreshTests(InfraFixture infra) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Moves a fresh login's access token inside the 30-second refresh skew.</summary>
    private static readonly TimeSpan IntoSkew = TimeSpan.FromSeconds(FakeIdp.ExpiresIn - 10);

    private IConnectionMultiplexer _redis = null!;

    public async ValueTask InitializeAsync() => _redis = await ConnectionMultiplexer.ConnectAsync(infra.RedisConnectionString);

    public async ValueTask DisposeAsync() => await _redis.DisposeAsync();

    private IDatabase Redis => _redis.GetDatabase();

    private TokenStore Store => new(_redis);

    private static string TokenKey(string sessionKey) => SessionDefaults.TokenKeyPrefix + sessionKey;

    private static string TicketKey(string sessionKey) => SessionDefaults.TicketKeyPrefix + sessionKey;

    /// <summary>Portal.Api on a real Kestrel port, so Legacy.Mvc's proxy can reach it over HTTP.</summary>
    private static string StartOnKestrel(ApiFactory api)
    {
        api.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        api.StartServer();
        return api.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
    }

    /// <summary>A destination for the proxy that answers 200 to anything and records each request's Authorization header.</summary>
    private sealed class StubApi(WebApplication app, string address, ConcurrentQueue<string?> received) : IAsyncDisposable
    {
        public string Address => address;

        /// <summary>The Authorization header of each request that reached the stub, in order (null: none).</summary>
        public ConcurrentQueue<string?> Received => received;

        public static async Task<StubApi> StartAsync()
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
            var app = builder.Build();
            var received = new ConcurrentQueue<string?>();
            app.Run(context =>
            {
                received.Enqueue(context.Request.Headers.Authorization.FirstOrDefault());
                return Task.CompletedTask;
            });
            await app.StartAsync(Ct);
            return new StubApi(app, app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single(), received);
        }

        public async ValueTask DisposeAsync() => await app.DisposeAsync();
    }

    [Fact]
    public async Task Parallel_requests_with_an_expiring_token_refresh_exactly_once()
    {
        var clock = new TestClock();
        await using var api = new ApiFactory(infra, clock);
        await using var legacy = new LegacyFactory(infra, clock, StartOnKestrel(api));
        using var client = legacy.CreateHttpsClient();
        var key = legacy.SessionKeyOf(await legacy.LoginThroughIdpAsync(client));
        var loginRefreshToken = legacy.Idp.LastIssued!.Value.RefreshToken;
        clock.Advance(IntoSkew);

        var responses = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => client.GetAsync("/api/me", Ct)));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        Assert.Equal(1, legacy.Idp.RefreshCount);
        var stored = await Store.ReadAsync(key);
        Assert.NotEqual(loginRefreshToken, stored!.RefreshToken);
        Assert.Equal(legacy.Idp.LastIssued!.Value.RefreshToken, stored.RefreshToken);
        Assert.Equal(legacy.Idp.LastIssued!.Value.AccessToken, stored.AccessToken);
        Assert.Equal(legacy.Idp.LastIssued!.Value.IdToken, stored.IdToken); // the refresh sent no id token: the login's is kept
        Assert.Equal(clock.GetUtcNow().AddSeconds(FakeIdp.ExpiresIn), stored.AccessExpiresAt);
    }

    [Fact]
    public async Task Fresh_token_is_not_refreshed()
    {
        var clock = new TestClock();
        await using var stub = await StubApi.StartAsync();
        await using var legacy = new LegacyFactory(infra, clock, stub.Address);
        using var client = legacy.CreateHttpsClient();
        var key = legacy.SessionKeyOf(await legacy.LoginThroughIdpAsync(client));
        var before = await Store.ReadAsync(key);
        clock.Advance(TimeSpan.FromSeconds(FakeIdp.ExpiresIn - 40)); // 40 seconds left: outside the 30-second skew

        var response = await client.GetAsync("/api/me", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0, legacy.Idp.RefreshCount);
        Assert.Equal(before, await Store.ReadAsync(key));
    }

    [Fact]
    public async Task Refresh_keeps_the_token_keys_ttl()
    {
        var clock = new TestClock();
        await using var stub = await StubApi.StartAsync();
        await using var legacy = new LegacyFactory(infra, clock, stub.Address);
        using var client = legacy.CreateHttpsClient();
        var key = legacy.SessionKeyOf(await legacy.LoginThroughIdpAsync(client));
        clock.Advance(IntoSkew);

        var response = await client.GetAsync("/api/me", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, legacy.Idp.RefreshCount);
        var ticketTtl = await Redis.KeyTimeToLiveAsync(TicketKey(key));
        var tokenTtl = await Redis.KeyTimeToLiveAsync(TokenKey(key));
        Assert.NotNull(tokenTtl);
        Assert.InRange((ticketTtl!.Value - tokenTtl.Value).Duration(), TimeSpan.Zero, TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task Invalid_grant_removes_the_session_and_answers_401()
    {
        var clock = new TestClock();
        await using var stub = await StubApi.StartAsync();
        await using var legacy = new LegacyFactory(infra, clock, stub.Address);
        using var client = legacy.CreateHttpsClient();
        var key = legacy.SessionKeyOf(await legacy.LoginThroughIdpAsync(client));
        legacy.Idp.RejectRefresh = true;
        clock.Advance(IntoSkew);

        var response = await client.GetAsync("/api/me", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync(Ct));
        Assert.Empty(stub.Received); // not proxied
        Assert.False(await Redis.KeyExistsAsync(TicketKey(key)));
        Assert.False(await Redis.KeyExistsAsync(TokenKey(key)));
        var next = await client.GetAsync("/companies", Ct);
        Assert.Equal(HttpStatusCode.Redirect, next.StatusCode);
        Assert.Equal("/", next.Headers.Location!.AbsolutePath);
    }

    [Fact]
    public async Task Proxied_request_carries_the_current_access_token()
    {
        var clock = new TestClock();
        await using var stub = await StubApi.StartAsync();
        await using var legacy = new LegacyFactory(infra, clock, stub.Address);
        using var client = legacy.CreateHttpsClient();
        await legacy.LoginThroughIdpAsync(client);
        var loginToken = legacy.Idp.LastIssued!.Value.AccessToken;

        await client.GetAsync("/api/me", Ct);
        clock.Advance(IntoSkew);
        await client.GetAsync("/api/me", Ct);

        var refreshedToken = legacy.Idp.LastIssued!.Value.AccessToken;
        Assert.NotEqual(loginToken, refreshedToken);
        Assert.Equal(["Bearer " + loginToken, "Bearer " + refreshedToken], stub.Received.ToArray());
    }

    [Fact]
    public async Task Session_without_tokens_is_proxied_without_a_token()
    {
        await using var stub = await StubApi.StartAsync();
        await using var legacy = new LegacyFactory(infra, apiAddress: stub.Address);
        await legacy.SignInAsync();
        using var client = legacy.CreateHttpsClient();

        var response = await client.GetAsync("/api/me", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([null], stub.Received.ToArray());
        Assert.Equal(0, legacy.Idp.RefreshCount);
    }

    [Fact]
    public async Task Lock_is_released_only_by_its_owner()
    {
        var sessionKey = "lock-test-" + Guid.NewGuid();
        Assert.True(await TokenRefresher.TryLockAsync(Redis, sessionKey, "other"));
        Assert.False(await TokenRefresher.TryLockAsync(Redis, sessionKey, "mine"));

        Assert.False(await TokenRefresher.ReleaseLockAsync(Redis, sessionKey, "mine"));
        Assert.Equal("other", (string?)await Redis.StringGetAsync(TokenRefresher.LockKeyOf(sessionKey)));

        Assert.True(await TokenRefresher.ReleaseLockAsync(Redis, sessionKey, "other"));
        Assert.False(await Redis.KeyExistsAsync(TokenRefresher.LockKeyOf(sessionKey)));
    }

    [Fact]
    public async Task Refresh_after_logout_does_not_bring_the_tokens_back()
    {
        await using var legacy = new LegacyFactory(infra);
        using var client = legacy.CreateHttpsClient();
        var key = legacy.SessionKeyOf(await legacy.LoginThroughIdpAsync(client));
        var tokens = await Store.ReadAsync(key);
        await Redis.KeyDeleteAsync([TicketKey(key), TokenKey(key)]); // what logout does

        var written = await Store.ReplaceAsync(key, tokens! with { AccessToken = "late-refresh" });

        Assert.False(written);
        Assert.False(await Redis.KeyExistsAsync(TokenKey(key)));
    }
}
