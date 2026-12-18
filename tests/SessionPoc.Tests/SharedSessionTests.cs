using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using SessionPoc.Session;
using SessionPoc.Tests.Support;
using StackExchange.Redis;

namespace SessionPoc.Tests;

/// <summary>Both apps on one Redis: a cookie that Legacy.Mvc issued is sent to Portal.Api directly, or through the proxy.</summary>
[Collection(InfraCollection.Name)]
public sealed class SharedSessionTests(InfraFixture infra) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IConnectionMultiplexer _redis = null!;

    public async ValueTask InitializeAsync() => _redis = await ConnectionMultiplexer.ConnectAsync(infra.RedisConnectionString);

    public async ValueTask DisposeAsync() => await _redis.DisposeAsync();

    private IDatabase Redis => _redis.GetDatabase();

    private static Task<HttpResponseMessage> GetWithCookieAsync(HttpClient client, string url, string cookie)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("Cookie", $"{SessionDefaults.CookieName}={cookie}");
        return client.SendAsync(request, Ct);
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;

    private static string[] PropertyNames(JsonElement element) => element.EnumerateObject().Select(p => p.Name).ToArray();

    private async Task<AuthenticationTicket> StoredTicketAsync(string key) =>
        TicketSerializer.Default.Deserialize((byte[])(await Redis.StringGetAsync(SessionDefaults.TicketKeyPrefix + key))!)!;

    [Fact]
    public async Task Cookie_from_legacy_is_accepted_by_api()
    {
        await using var legacy = new LegacyFactory(infra);
        await using var api = new ApiFactory(infra);
        var cookie = await legacy.SignInAsync();
        using var client = api.CreateHttpsClient();

        var response = await GetWithCookieAsync(client, "/api/me", cookie);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var me = await JsonAsync(response);
        Assert.Equal("Anna Berg", me.GetProperty("name").GetString());
        Assert.Equal("Retail", me.GetProperty("portfolio").GetProperty("name").GetString());
        Assert.Equal("Simple", me.GetProperty("mode").GetString());
    }

    [Fact]
    public async Task Me_has_the_documented_shape()
    {
        await using var legacy = new LegacyFactory(infra);
        await using var api = new ApiFactory(infra);
        var cookie = await legacy.SignInAsync();
        using var client = api.CreateHttpsClient();

        var me = await JsonAsync(await GetWithCookieAsync(client, "/api/me", cookie));

        Assert.Equal(["name", "idp", "portfolio", "portfolios", "mode", "settingsVersion", "session"], PropertyNames(me));
        Assert.Equal("staff", me.GetProperty("idp").GetString());
        Assert.Equal(["id", "name"], PropertyNames(me.GetProperty("portfolio")));
        Assert.Equal(1, me.GetProperty("portfolio").GetProperty("id").GetInt32());
        Assert.Equal(1, me.GetProperty("settingsVersion").GetInt32());
        var portfolios = me.GetProperty("portfolios").EnumerateArray().ToArray();
        Assert.Equal(2, portfolios.Length);
        Assert.Equal(["id", "name"], PropertyNames(portfolios[0]));
        var session = me.GetProperty("session");
        Assert.Equal(["keyPrefix", "renewedAt", "expiresAt", "tokenExpiresAt"], PropertyNames(session));
        Assert.Equal(legacy.SessionKeyOf(cookie)[..6], session.GetProperty("keyPrefix").GetString());
        Assert.Equal(TimeSpan.FromMinutes(30), session.GetProperty("expiresAt").GetDateTimeOffset() - session.GetProperty("renewedAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task Companies_has_the_documented_shape()
    {
        await using var legacy = new LegacyFactory(infra);
        await using var api = new ApiFactory(infra);
        var cookie = await legacy.SignInAsync();
        using var client = api.CreateHttpsClient();

        var search = await JsonAsync(await GetWithCookieAsync(client, "/api/companies?q=ik", cookie));

        Assert.Equal(["portfolio", "companies"], PropertyNames(search));
        Assert.Equal(["id", "name"], PropertyNames(search.GetProperty("portfolio")));
        Assert.Equal(1, search.GetProperty("portfolio").GetProperty("id").GetInt32());
        var ikea = Assert.Single(search.GetProperty("companies").EnumerateArray());
        Assert.Equal(["id", "name", "sector", "country"], PropertyNames(ikea));
        Assert.Equal("IKEA", ikea.GetProperty("name").GetString());
        Assert.Equal("Home furnishing", ikea.GetProperty("sector").GetString());
        Assert.Equal("Sweden", ikea.GetProperty("country").GetString());
    }

    [Theory]
    [InlineData("/api/me")]
    [InlineData("/api/companies")]
    public async Task Portfolio_not_the_users_own_is_403_with_no_redirect(string url)
    {
        await using var legacy = new LegacyFactory(infra);
        await using var api = new ApiFactory(infra);
        var cookie = await legacy.SignInAsync(portfolio: 99);
        using var client = api.CreateHttpsClient();

        var response = await GetWithCookieAsync(client, url, cookie);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task Cookie_holds_only_the_session_key()
    {
        await using var legacy = new LegacyFactory(infra);
        var cookie = await legacy.SignInAsync();

        var ticket = legacy.Unprotect(cookie);

        var claim = Assert.Single(ticket!.Principal.Claims);
        Assert.True(await Redis.KeyExistsAsync(SessionDefaults.TicketKeyPrefix + claim.Value));
    }

    [Fact]
    public async Task Api_does_not_renew_or_remove()
    {
        var clock = new TestClock();
        await using var legacy = new LegacyFactory(infra, clock);
        await using var api = new ApiFactory(infra, clock);
        var cookie = await legacy.SignInAsync();
        var redisKey = SessionDefaults.TicketKeyPrefix + legacy.SessionKeyOf(cookie);
        byte[]? before = await Redis.StringGetAsync(redisKey);
        using var client = api.CreateHttpsClient();

        clock.Advance(TimeSpan.FromMinutes(16));
        var pastHalfLife = await GetWithCookieAsync(client, "/api/me", cookie);

        Assert.Equal(HttpStatusCode.OK, pastHalfLife.StatusCode);
        Assert.False(pastHalfLife.Headers.Contains("Set-Cookie"));
        Assert.Equal(before, (byte[]?)await Redis.StringGetAsync(redisKey));

        clock.Advance(TimeSpan.FromMinutes(15));
        var pastExpiry = await GetWithCookieAsync(client, "/api/me", cookie);

        Assert.Equal(HttpStatusCode.Unauthorized, pastExpiry.StatusCode);
        Assert.True(await Redis.KeyExistsAsync(redisKey));
    }

    [Fact]
    public async Task Legacy_renews_after_half_life()
    {
        var clock = new TestClock();
        await using var legacy = new LegacyFactory(infra, clock);
        var cookie = await legacy.SignInAsync();
        var key = legacy.SessionKeyOf(cookie);
        var before = await StoredTicketAsync(key);
        using var client = legacy.CreateHttpsClient();

        clock.Advance(TimeSpan.FromMinutes(16));
        var response = await client.GetAsync("/companies", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(response.Headers.GetValues("Set-Cookie"), c => c.StartsWith(SessionDefaults.CookieName + "="));
        Assert.Equal(key, legacy.SessionKeyOf(legacy.AuthCookie!));
        var after = await StoredTicketAsync(key);
        Assert.Equal(before.Properties.ExpiresUtc + TimeSpan.FromMinutes(16), after.Properties.ExpiresUtc);
    }

    [Fact]
    public async Task Session_missing_in_redis_is_signed_out()
    {
        await using var legacy = new LegacyFactory(infra);
        await using var api = new ApiFactory(infra);
        var cookie = await legacy.SignInAsync();
        await Redis.KeyDeleteAsync(SessionDefaults.TicketKeyPrefix + legacy.SessionKeyOf(cookie));
        using var apiClient = api.CreateHttpsClient();
        using var legacyClient = legacy.CreateHttpsClient();

        var apiResponse = await GetWithCookieAsync(apiClient, "/api/me", cookie);
        var pageResponse = await legacyClient.GetAsync("/companies", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, apiResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, pageResponse.StatusCode);
        Assert.Equal("/", pageResponse.Headers.Location!.AbsolutePath);
    }

    /// <summary>Portal.Api on a real Kestrel port, so Legacy.Mvc's proxy can reach it over HTTP.</summary>
    private static string StartOnKestrel(ApiFactory api)
    {
        api.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        api.StartServer();
        return api.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
    }

    [Fact]
    public async Task Api_through_proxy_without_cookie_is_401_with_no_redirect()
    {
        await using var api = new ApiFactory(infra);
        await using var legacy = new LegacyFactory(infra, apiAddress: StartOnKestrel(api));
        using var client = legacy.CreateHttpsClient();

        var response = await client.GetAsync("/api/me", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task Api_through_proxy_reads_the_cookie()
    {
        await using var api = new ApiFactory(infra);
        await using var legacy = new LegacyFactory(infra, apiAddress: StartOnKestrel(api));
        await legacy.SignInAsync();
        using var client = legacy.CreateHttpsClient();

        var response = await client.GetAsync("/api/me", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Anna Berg", (await JsonAsync(response)).GetProperty("name").GetString());
    }

    [Fact]
    public async Task Proxied_api_call_past_half_life_renews_the_session()
    {
        var clock = new TestClock();
        await using var api = new ApiFactory(infra, clock);
        await using var legacy = new LegacyFactory(infra, clock, StartOnKestrel(api));
        var key = legacy.SessionKeyOf(await legacy.SignInAsync());
        var before = await StoredTicketAsync(key);
        using var client = legacy.CreateHttpsClient();

        clock.Advance(TimeSpan.FromMinutes(16));
        var response = await client.GetAsync("/api/me", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(response.Headers.GetValues("Set-Cookie"), c => c.StartsWith(SessionDefaults.CookieName + "="));
        Assert.Equal(key, legacy.SessionKeyOf(legacy.AuthCookie!));
        Assert.Equal(before.Properties.ExpiresUtc + TimeSpan.FromMinutes(16), (await StoredTicketAsync(key)).Properties.ExpiresUtc);
    }
}
