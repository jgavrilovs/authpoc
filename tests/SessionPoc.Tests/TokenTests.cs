using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Web;
using SessionPoc.Session;
using SessionPoc.Tests.Support;
using StackExchange.Redis;

namespace SessionPoc.Tests;

/// <summary>The tokens from login live in Redis beside the session, under the session's key, and go with it.</summary>
[Collection(InfraCollection.Name)]
public sealed partial class TokenTests(InfraFixture infra) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IConnectionMultiplexer _redis = null!;

    public async ValueTask InitializeAsync() => _redis = await ConnectionMultiplexer.ConnectAsync(infra.RedisConnectionString);

    public async ValueTask DisposeAsync() => await _redis.DisposeAsync();

    private IDatabase Redis => _redis.GetDatabase();

    private static string TokenKey(string sessionKey) => SessionDefaults.TokenKeyPrefix + sessionKey;

    private static string TicketKey(string sessionKey) => SessionDefaults.TicketKeyPrefix + sessionKey;

    [GeneratedRegex("""name="__RequestVerificationToken" type="hidden" value="([^"]+)" """)]
    private static partial Regex AntiforgeryField();

    private static async Task<HttpResponseMessage> LogoutAsync(HttpClient client)
    {
        var page = await (await client.GetAsync("/logout", Ct)).Content.ReadAsStringAsync(Ct);
        var fields = new Dictionary<string, string> { ["__RequestVerificationToken"] = AntiforgeryField().Match(page).Groups[1].Value };
        return await client.PostAsync("/logout", new FormUrlEncodedContent(fields), Ct);
    }

    private static Task<HttpResponseMessage> GetWithCookieAsync(HttpClient client, string url, string cookie)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("Cookie", $"{SessionDefaults.CookieName}={cookie}");
        return client.SendAsync(request, Ct);
    }

    private async Task AssertSameTtlAsync(string sessionKey)
    {
        var ticketTtl = await Redis.KeyTimeToLiveAsync(TicketKey(sessionKey));
        var tokenTtl = await Redis.KeyTimeToLiveAsync(TokenKey(sessionKey));
        Assert.NotNull(ticketTtl);
        Assert.NotNull(tokenTtl);
        Assert.InRange((ticketTtl.Value - tokenTtl.Value).Duration(), TimeSpan.Zero, TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task Login_stores_tokens_under_the_session_key()
    {
        var clock = new TestClock();
        await using var legacy = new LegacyFactory(infra, clock);
        using var client = legacy.CreateHttpsClient();

        var key = legacy.SessionKeyOf(await legacy.LoginThroughIdpAsync(client));

        var issued = legacy.Idp.LastIssued!.Value;
        var stored = await new TokenStore(_redis).ReadAsync(key);
        Assert.Equal(
            new SessionTokens(issued.AccessToken, issued.RefreshToken, issued.IdToken, clock.GetUtcNow().AddSeconds(FakeIdp.ExpiresIn)),
            stored);
        await AssertSameTtlAsync(key);
    }

    [Fact]
    public async Task Tokens_are_not_in_the_ticket_or_the_cookie()
    {
        await using var legacy = new LegacyFactory(infra);
        using var client = legacy.CreateHttpsClient();

        var cookie = await legacy.LoginThroughIdpAsync(client);

        var ticket = Encoding.UTF8.GetString((byte[])(await Redis.StringGetAsync(TicketKey(legacy.SessionKeyOf(cookie))))!);
        var issued = legacy.Idp.LastIssued!.Value;
        foreach (var token in new[] { issued.AccessToken, issued.RefreshToken, issued.IdToken })
        {
            Assert.DoesNotContain(token, ticket);
            Assert.DoesNotContain(token, cookie);
        }
        Assert.DoesNotContain(".Token.", ticket); // what SaveTokens would add to the ticket's properties
    }

    [Fact]
    public async Task Logout_removes_the_tokens_and_sends_the_id_token_hint()
    {
        await using var legacy = new LegacyFactory(infra);
        using var client = legacy.CreateHttpsClient();
        var key = legacy.SessionKeyOf(await legacy.LoginThroughIdpAsync(client));

        var response = await LogoutAsync(client);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var location = response.Headers.Location!;
        Assert.Equal(LegacyFactory.IdpOrigin + "/logout", location.GetLeftPart(UriPartial.Path));
        var query = HttpUtility.ParseQueryString(location.Query);
        Assert.Equal(legacy.Idp.LastIssued!.Value.IdToken, query["id_token_hint"]);
        Assert.Null(query["client_id"]);
        Assert.Equal("https://localhost/signout-callback-staff", query["post_logout_redirect_uri"]);
        Assert.False(await Redis.KeyExistsAsync(TicketKey(key)));
        Assert.False(await Redis.KeyExistsAsync(TokenKey(key)));
    }

    [Fact]
    public async Task Renewal_extends_the_token_key()
    {
        var clock = new TestClock();
        await using var legacy = new LegacyFactory(infra, clock);
        using var client = legacy.CreateHttpsClient();
        var key = legacy.SessionKeyOf(await legacy.LoginThroughIdpAsync(client));
        // Shorten the token key, so the renewal visibly gives it the ticket's lifetime again.
        await Redis.KeyExpireAsync(TokenKey(key), TimeSpan.FromMinutes(1));
        clock.Advance(TimeSpan.FromMinutes(16)); // past half of the 30-minute lifetime: the next request renews

        var response = await client.GetAsync("/companies", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(await Redis.KeyTimeToLiveAsync(TokenKey(key)) > TimeSpan.FromMinutes(29));
        await AssertSameTtlAsync(key);
    }

    [Fact]
    public async Task Second_login_removes_the_first_sessions_tokens()
    {
        await using var legacy = new LegacyFactory(infra);
        using var client = legacy.CreateHttpsClient();
        var annaTab = await legacy.StartLoginAsync(client, "staff");
        var carlTab = await legacy.StartLoginAsync(client, "customers");
        await legacy.FinishLoginAsync(client, annaTab, "anna", "Anna Berg");
        var annaKey = legacy.SessionKeyOf(legacy.AuthCookie!);

        await legacy.FinishLoginAsync(client, carlTab, "carl", "Carl Lund");

        var carlKey = legacy.SessionKeyOf(legacy.AuthCookie!);
        Assert.NotEqual(annaKey, carlKey);
        Assert.False(await Redis.KeyExistsAsync(TokenKey(annaKey)));
        Assert.Equal(legacy.Idp.LastIssued!.Value.AccessToken, (await new TokenStore(_redis).ReadAsync(carlKey))?.AccessToken);
    }

    [Fact]
    public async Task Me_shows_when_the_token_expires()
    {
        var clock = new TestClock();
        await using var legacy = new LegacyFactory(infra, clock);
        await using var api = new ApiFactory(infra, clock);
        using var client = legacy.CreateHttpsClient();
        var cookie = await legacy.LoginThroughIdpAsync(client);
        var expected = clock.GetUtcNow().AddSeconds(FakeIdp.ExpiresIn);
        using var apiClient = api.CreateHttpsClient();

        var meBody = await (await GetWithCookieAsync(apiClient, "/api/me", cookie)).Content.ReadAsStringAsync(Ct);
        var page = await (await client.GetAsync("/companies", Ct)).Content.ReadAsStringAsync(Ct);

        var session = JsonDocument.Parse(meBody).RootElement.GetProperty("session");
        Assert.Equal(expected, session.GetProperty("tokenExpiresAt").GetDateTimeOffset());
        Assert.Matches($"""<dt>Token expires at</dt>\s*<dd><time datetime="[^"]+">{expected:HH:mm:ss} UTC</time>""", page);
        var issued = legacy.Idp.LastIssued!.Value;
        foreach (var token in new[] { issued.AccessToken, issued.RefreshToken, issued.IdToken })
        {
            Assert.DoesNotContain(token, meBody);
            Assert.DoesNotContain(token, page);
        }
    }

    [Fact]
    public async Task Session_without_tokens_still_works()
    {
        await using var legacy = new LegacyFactory(infra);
        await using var api = new ApiFactory(infra);
        var cookie = await legacy.SignInAsync();
        var key = legacy.SessionKeyOf(cookie);
        using var client = legacy.CreateHttpsClient();
        using var apiClient = api.CreateHttpsClient();

        var page = await client.GetAsync("/companies", Ct);
        var me = await GetWithCookieAsync(apiClient, "/api/me", cookie);
        var logout = await LogoutAsync(client);

        Assert.False(await Redis.KeyExistsAsync(TokenKey(key)));
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.DoesNotContain("Token expires at", await page.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        var session = JsonDocument.Parse(await me.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("session");
        Assert.Equal(JsonValueKind.Null, session.GetProperty("tokenExpiresAt").ValueKind);
        // No id token to hint with: logout still names the client, as before Stage 4.
        Assert.Equal(HttpStatusCode.Redirect, logout.StatusCode);
        var query = HttpUtility.ParseQueryString(logout.Headers.Location!.Query);
        Assert.Null(query["id_token_hint"]);
        Assert.Equal("portal", query["client_id"]);
        Assert.False(await Redis.KeyExistsAsync(TicketKey(key)));
    }
}
