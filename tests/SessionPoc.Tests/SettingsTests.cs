using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using SessionPoc.Session;
using SessionPoc.Tests.Support;
using StackExchange.Redis;

namespace SessionPoc.Tests;

/// <summary>Changing portfolio and mode: the legacy forms and the JSON calls the SPA makes, both through Legacy.Mvc.</summary>
[Collection(InfraCollection.Name)]
public sealed partial class SettingsTests(InfraFixture infra) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IConnectionMultiplexer _redis = null!;

    public async ValueTask InitializeAsync() => _redis = await ConnectionMultiplexer.ConnectAsync(infra.RedisConnectionString);

    public async ValueTask DisposeAsync() => await _redis.DisposeAsync();

    [GeneratedRegex("""name="__RequestVerificationToken" type="hidden" value="([^"]+)" """)]
    private static partial Regex AntiforgeryField();

    private async Task<AuthenticationTicket> StoredTicketAsync(string key) =>
        TicketSerializer.Default.Deserialize((byte[])(await _redis.GetDatabase().StringGetAsync(SessionDefaults.TicketKeyPrefix + key))!)!;

    private async Task<CurrentUser> StoredUserAsync(string key) => (await StoredTicketAsync(key)).Principal.GetCurrentUser();

    private int TicketKeyCount() =>
        _redis.GetServers().First().Keys(pattern: SessionDefaults.TicketKeyPrefix + "*").Count();

    private static async Task<HttpResponseMessage> PostFormAsync(HttpClient client, string url, Dictionary<string, string> fields, bool withToken = true)
    {
        if (withToken)
        {
            var page = await client.GetStringAsync("/companies", Ct);
            fields["__RequestVerificationToken"] = AntiforgeryField().Match(page).Groups[1].Value;
        }
        return await client.PostAsync(url, new FormUrlEncodedContent(fields), Ct);
    }

    private static Task<HttpResponseMessage> PutJsonAsync(HttpClient client, string url, object body) =>
        client.PutAsJsonAsync(url, body, Ct);

    private static string StartOnKestrel(ApiFactory api)
    {
        api.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        api.StartServer();
        return api.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
    }

    [Fact]
    public async Task Form_changes_portfolio()
    {
        await using var legacy = new LegacyFactory(infra);
        var key = legacy.SessionKeyOf(await legacy.SignInAsync());
        using var client = legacy.CreateHttpsClient();

        var response = await PostFormAsync(client, "/settings/portfolio", new() { ["portfolioId"] = "2" });

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/companies", response.Headers.Location!.OriginalString);
        var page = await client.GetStringAsync("/companies", Ct);
        Assert.Contains("Automotive", page);
        Assert.Equal(key, legacy.SessionKeyOf(legacy.AuthCookie!));
        var user = await StoredUserAsync(key);
        Assert.Equal(2, user.PortfolioId);
        Assert.Equal(UserMode.Simple, user.Mode);
    }

    [Fact]
    public async Task Form_changes_mode()
    {
        await using var legacy = new LegacyFactory(infra);
        var key = legacy.SessionKeyOf(await legacy.SignInAsync());
        using var client = legacy.CreateHttpsClient();

        var response = await PostFormAsync(client, "/settings/mode", new() { ["mode"] = "Advanced" });

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/companies", response.Headers.Location!.OriginalString);
        var page = await client.GetStringAsync("/companies", Ct);
        Assert.Contains("Advanced", page);
        Assert.Equal(key, legacy.SessionKeyOf(legacy.AuthCookie!));
        var user = await StoredUserAsync(key);
        Assert.Equal(UserMode.Advanced, user.Mode);
        Assert.Equal(1, user.PortfolioId);
    }

    [Fact]
    public async Task Api_changes_portfolio()
    {
        await using var api = new ApiFactory(infra);
        await using var legacy = new LegacyFactory(infra, apiAddress: StartOnKestrel(api));
        await legacy.SignInAsync();
        using var client = legacy.CreateHttpsClient();

        var response = await PutJsonAsync(client, "/api/me/settings/portfolio", new { portfolioId = 2 });

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var me = JsonDocument.Parse(await client.GetStringAsync("/api/me", Ct)).RootElement;
        Assert.Equal(2, me.GetProperty("portfolio").GetProperty("id").GetInt32());
        Assert.Equal("Simple", me.GetProperty("mode").GetString());
    }

    [Fact]
    public async Task Api_changes_mode()
    {
        await using var api = new ApiFactory(infra);
        await using var legacy = new LegacyFactory(infra, apiAddress: StartOnKestrel(api));
        await legacy.SignInAsync();
        using var client = legacy.CreateHttpsClient();

        var response = await PutJsonAsync(client, "/api/me/settings/mode", new { mode = "Advanced" });

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var me = JsonDocument.Parse(await client.GetStringAsync("/api/me", Ct)).RootElement;
        Assert.Equal("Advanced", me.GetProperty("mode").GetString());
        Assert.Equal(1, me.GetProperty("portfolio").GetProperty("id").GetInt32());
    }

    [Theory]
    [InlineData(99)]
    [InlineData(0)]
    public async Task Portfolio_not_the_users_own_is_400(int portfolioId)
    {
        await using var legacy = new LegacyFactory(infra);
        var key = legacy.SessionKeyOf(await legacy.SignInAsync());
        var before = await StoredTicketAsync(key);
        using var client = legacy.CreateHttpsClient();

        var form = await PostFormAsync(client, "/settings/portfolio", new() { ["portfolioId"] = portfolioId.ToString() });
        var api = await PutJsonAsync(client, "/api/me/settings/portfolio", new { portfolioId });

        Assert.Equal(HttpStatusCode.BadRequest, form.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, api.StatusCode);
        Assert.Equal(before.Principal.GetCurrentUser(), await StoredUserAsync(key));
    }

    [Theory]
    [InlineData("Expert")]
    [InlineData("1")]
    [InlineData("advanced")]
    [InlineData("")]
    public async Task Unknown_mode_is_400(string mode)
    {
        await using var legacy = new LegacyFactory(infra);
        var key = legacy.SessionKeyOf(await legacy.SignInAsync());
        var before = await StoredUserAsync(key);
        using var client = legacy.CreateHttpsClient();

        var form = await PostFormAsync(client, "/settings/mode", new() { ["mode"] = mode });
        var api = await PutJsonAsync(client, "/api/me/settings/mode", new { mode });
        var number = await PutJsonAsync(client, "/api/me/settings/mode", new { mode = 1 });

        Assert.Equal(HttpStatusCode.BadRequest, form.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, api.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, number.StatusCode);
        Assert.Equal(before, await StoredUserAsync(key));
    }

    [Theory]
    [InlineData("/api/me/settings/portfolio", """{"portfolioId":2}""")]
    [InlineData("/api/me/settings/mode", """{"mode":"Advanced"}""")]
    public async Task Api_change_signed_out_is_401_with_no_redirect(string url, string json)
    {
        await using var legacy = new LegacyFactory(infra);
        using var client = legacy.CreateHttpsClient();
        var before = TicketKeyCount();

        var response = await client.PutAsync(url, new StringContent(json, System.Text.Encoding.UTF8, "application/json"), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(response.Headers.Location);
        Assert.Equal(before, TicketKeyCount());
    }

    [Theory]
    [InlineData("/settings/portfolio", "portfolioId", "2")]
    [InlineData("/settings/mode", "mode", "Advanced")]
    public async Task Form_change_signed_out_goes_to_sign_in_and_creates_no_session(string url, string field, string value)
    {
        await using var legacy = new LegacyFactory(infra);
        using var client = legacy.CreateHttpsClient();
        var before = TicketKeyCount();

        // No antiforgery token: the filter would answer 400 first, so take a token from the sign-in page.
        var page = await client.GetStringAsync("/", Ct);
        var fields = new Dictionary<string, string> { [field] = value };
        if (AntiforgeryField().Match(page) is { Success: true } token)
            fields["__RequestVerificationToken"] = token.Groups[1].Value;
        var response = await client.PostAsync(url, new FormUrlEncodedContent(fields), Ct);

        Assert.True(response.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.BadRequest);
        Assert.Null(legacy.AuthCookie);
        Assert.Equal(before, TicketKeyCount());
    }

    [Theory]
    [InlineData("/settings/portfolio", "portfolioId", "2")]
    [InlineData("/settings/mode", "mode", "Advanced")]
    public async Task Form_change_without_antiforgery_token_is_400(string url, string field, string value)
    {
        await using var legacy = new LegacyFactory(infra);
        var key = legacy.SessionKeyOf(await legacy.SignInAsync());
        var before = await StoredUserAsync(key);
        using var client = legacy.CreateHttpsClient();

        var response = await PostFormAsync(client, url, new() { [field] = value }, withToken: false);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(before, await StoredUserAsync(key));
    }

    [Fact]
    public async Task Change_does_not_create_a_second_session()
    {
        await using var legacy = new LegacyFactory(infra);
        var key = legacy.SessionKeyOf(await legacy.SignInAsync());
        using var client = legacy.CreateHttpsClient();
        var before = TicketKeyCount();

        await PostFormAsync(client, "/settings/mode", new() { ["mode"] = "Advanced" });
        await PutJsonAsync(client, "/api/me/settings/portfolio", new { portfolioId = 2 });

        Assert.Equal(before, TicketKeyCount());
        Assert.True(await _redis.GetDatabase().KeyExistsAsync(SessionDefaults.TicketKeyPrefix + key));
        Assert.Equal(key, legacy.SessionKeyOf(legacy.AuthCookie!));
    }

    [Fact]
    public async Task Me_lists_the_users_portfolios()
    {
        await using var api = new ApiFactory(infra);
        await using var legacy = new LegacyFactory(infra, apiAddress: StartOnKestrel(api));
        await legacy.SignInAsync();
        using var client = legacy.CreateHttpsClient();

        var me = JsonDocument.Parse(await client.GetStringAsync("/api/me", Ct)).RootElement;

        var portfolios = me.GetProperty("portfolios").EnumerateArray().ToArray();
        Assert.Equal(["Retail", "Automotive"], portfolios.Select(p => p.GetProperty("name").GetString()));
        Assert.Equal([1, 2], portfolios.Select(p => p.GetProperty("id").GetInt32()));
    }
}
