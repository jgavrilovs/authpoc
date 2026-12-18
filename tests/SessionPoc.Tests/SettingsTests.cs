using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using SessionPoc.Session;
using SessionPoc.Settings;
using SessionPoc.Tests.Support;
using StackExchange.Redis;

namespace SessionPoc.Tests;

/// <summary>
/// Changing portfolio and mode: the legacy forms and the JSON calls the SPA makes, both through Legacy.Mvc. On Separate
/// storage (the default) unless a test says Ticket. The test sign-in resets anna's settings to version 1.
/// </summary>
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

    private async Task<byte[]> StoredTicketBytesAsync(string key) =>
        (byte[])(await _redis.GetDatabase().StringGetAsync(SessionDefaults.TicketKeyPrefix + key))!;

    private Task<UserSettings?> StoredSettingsAsync() => StoredSettings.RowAsync(infra);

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
        Assert.Equal(new UserSettings(2, UserMode.Simple, 2), await StoredSettingsAsync());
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
        Assert.Equal(new UserSettings(1, UserMode.Advanced, 2), await StoredSettingsAsync());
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
        var settings = JsonDocument.Parse(await client.GetStringAsync("/api/me/settings", Ct)).RootElement;
        Assert.Equal(2, settings.GetProperty("portfolio").GetProperty("id").GetInt32());
        Assert.Equal("Simple", settings.GetProperty("mode").GetString());
        Assert.Equal(2, settings.GetProperty("version").GetInt32());
        Assert.Equal(new UserSettings(2, UserMode.Simple, 2), await StoredSettingsAsync());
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
        var settings = JsonDocument.Parse(await client.GetStringAsync("/api/me/settings", Ct)).RootElement;
        Assert.Equal("Advanced", settings.GetProperty("mode").GetString());
        Assert.Equal(1, settings.GetProperty("portfolio").GetProperty("id").GetInt32());
        Assert.Equal(2, settings.GetProperty("version").GetInt32());
        Assert.Equal(new UserSettings(1, UserMode.Advanced, 2), await StoredSettingsAsync());
    }

    [Theory]
    [InlineData(99)]
    [InlineData(0)]
    public async Task Portfolio_not_the_users_own_is_400(int portfolioId)
    {
        await using var legacy = new LegacyFactory(infra);
        await legacy.SignInAsync();
        var before = await StoredSettingsAsync();
        using var client = legacy.CreateHttpsClient();

        var form = await PostFormAsync(client, "/settings/portfolio", new() { ["portfolioId"] = portfolioId.ToString() });
        var api = await PutJsonAsync(client, "/api/me/settings/portfolio", new { portfolioId });

        Assert.Equal(HttpStatusCode.BadRequest, form.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, api.StatusCode);
        Assert.Equal(before, await StoredSettingsAsync());
    }

    [Theory]
    [InlineData("Expert")]
    [InlineData("1")]
    [InlineData("advanced")]
    [InlineData("")]
    public async Task Unknown_mode_is_400(string mode)
    {
        await using var legacy = new LegacyFactory(infra);
        await legacy.SignInAsync();
        var before = await StoredSettingsAsync();
        using var client = legacy.CreateHttpsClient();

        var form = await PostFormAsync(client, "/settings/mode", new() { ["mode"] = mode });
        var api = await PutJsonAsync(client, "/api/me/settings/mode", new { mode });
        var number = await PutJsonAsync(client, "/api/me/settings/mode", new { mode = 1 });

        Assert.Equal(HttpStatusCode.BadRequest, form.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, api.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, number.StatusCode);
        Assert.Equal(before, await StoredSettingsAsync());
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

        // No antiforgery token is needed: [Authorize] is checked by the authorization middleware, before MVC's filters.
        var fields = new Dictionary<string, string> { [field] = value };
        var response = await client.PostAsync(url, new FormUrlEncodedContent(fields), Ct);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/", response.Headers.Location!.OriginalString);
        Assert.Null(legacy.AuthCookie);
        Assert.Equal(before, TicketKeyCount());
    }

    [Theory]
    [InlineData("/settings/portfolio", "portfolioId", "2")]
    [InlineData("/settings/mode", "mode", "Advanced")]
    public async Task Form_change_without_antiforgery_token_is_400(string url, string field, string value)
    {
        await using var legacy = new LegacyFactory(infra);
        await legacy.SignInAsync();
        var before = await StoredSettingsAsync();
        using var client = legacy.CreateHttpsClient();

        var response = await PostFormAsync(client, url, new() { [field] = value }, withToken: false);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(before, await StoredSettingsAsync());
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
    public async Task Settings_list_the_users_portfolios()
    {
        await using var api = new ApiFactory(infra);
        await using var legacy = new LegacyFactory(infra, apiAddress: StartOnKestrel(api));
        await legacy.SignInAsync();
        using var client = legacy.CreateHttpsClient();

        var settings = JsonDocument.Parse(await client.GetStringAsync("/api/me/settings", Ct)).RootElement;

        var portfolios = settings.GetProperty("portfolios").EnumerateArray().ToArray();
        Assert.Equal(["Retail", "Automotive"], portfolios.Select(p => p.GetProperty("name").GetString()));
        Assert.Equal([1, 2], portfolios.Select(p => p.GetProperty("id").GetInt32()));
    }

    [Theory]
    [InlineData("/api/me/settings/portfolio", """{"portfolioId":2}""", 2, "Simple")]
    [InlineData("/api/me/settings/mode", """{"mode":"Advanced"}""", 1, "Advanced")]
    public async Task Ticket_storage_change_rewrites_the_ticket(string url, string json, int portfolioId, string mode)
    {
        await using var legacy = new LegacyFactory(infra, storage: "Ticket");
        var key = legacy.SessionKeyOf(await legacy.SignInAsync());
        using var client = legacy.CreateHttpsClient();

        var response = await client.PutAsync(url, new StringContent(json, System.Text.Encoding.UTF8, "application/json"), Ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(key, legacy.SessionKeyOf(legacy.AuthCookie!));
        Assert.Equal(new UserSettings(portfolioId, Enum.Parse<UserMode>(mode), 0),
            TicketUserSettings.FromClaims((await StoredTicketAsync(key)).Principal));
    }

    [Fact]
    public async Task Version_goes_up_by_one_per_change()
    {
        await using var legacy = new LegacyFactory(infra);
        await legacy.SignInAsync();
        using var client = legacy.CreateHttpsClient();
        Assert.Equal(1, (await StoredSettingsAsync())!.Version);

        await PutJsonAsync(client, "/api/me/settings/mode", new { mode = "Advanced" });
        Assert.Equal(2, (await StoredSettingsAsync())!.Version);

        await PostFormAsync(client, "/settings/portfolio", new() { ["portfolioId"] = "2" });
        Assert.Equal(new UserSettings(2, UserMode.Advanced, 3), await StoredSettingsAsync());
    }

    [Fact]
    public async Task Settings_survive_logout_and_login()
    {
        await using var legacy = new LegacyFactory(infra);
        await legacy.SignInAsync();
        using var client = legacy.CreateHttpsClient();
        await PutJsonAsync(client, "/api/me/settings/portfolio", new { portfolioId = 2 });
        await PutJsonAsync(client, "/api/me/settings/mode", new { mode = "Advanced" });

        var logout = await PostFormAsync(client, "/logout", []);
        Assert.Equal(HttpStatusCode.Redirect, logout.StatusCode);
        Assert.Null(legacy.AuthCookie);
        // A real login (not the test sign-in, which resets the settings): the app's login step keeps the existing row.
        var login = await legacy.StartLoginAsync(client, "staff");
        await legacy.FinishLoginAsync(client, login, "anna", "Anna Berg");

        Assert.Equal(new UserSettings(2, UserMode.Advanced, 3), await StoredSettingsAsync());
        var page = await client.GetStringAsync("/companies", Ct);
        Assert.Contains("Automotive", page);
        Assert.Contains("<dt>Settings version</dt>", page);
    }

    [Fact]
    public async Task Login_moves_a_portfolio_that_is_no_longer_the_users_to_the_first_own_one()
    {
        await using var legacy = new LegacyFactory(infra);
        // Test sign-in with portfolio 99 (anna does not own it): a bad row, and no cache key yet.
        await legacy.SignInAsync(portfolio: 99);
        using var client = legacy.CreateHttpsClient();
        // This request fills the cache with the bad row.
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/companies", Ct)).StatusCode);
        Assert.Equal(new UserSettings(99, UserMode.Simple, 1), await StoredSettingsAsync());

        // Drop the session cookie, as a logout would (the 403 pages have no logout form here). Then a real login (the
        // test sign-in would reset the row): the app's login step repairs the row and the cache.
        foreach (Cookie cookie in legacy.Cookies.GetCookies(LegacyFactory.Origin))
            cookie.Expired = true;
        var login = await legacy.StartLoginAsync(client, "staff");
        await legacy.FinishLoginAsync(client, login, "anna", "Anna Berg");

        Assert.Equal(new UserSettings(1, UserMode.Simple, 2), await StoredSettingsAsync());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/companies", Ct)).StatusCode);
    }

    [Fact]
    public async Task Ticket_is_not_rewritten_by_a_change()
    {
        await using var legacy = new LegacyFactory(infra);
        var key = legacy.SessionKeyOf(await legacy.SignInAsync());
        using var client = legacy.CreateHttpsClient();
        var before = await StoredTicketBytesAsync(key);

        await PostFormAsync(client, "/settings/mode", new() { ["mode"] = "Advanced" });
        await PutJsonAsync(client, "/api/me/settings/portfolio", new { portfolioId = 2 });

        Assert.Equal(new UserSettings(2, UserMode.Advanced, 3), await StoredSettingsAsync());
        Assert.Equal(before, await StoredTicketBytesAsync(key));
        Assert.Equal(["sub", "name", "idp"], (await StoredTicketAsync(key)).Principal.Claims.Select(c => c.Type));
    }

    [Fact]
    public async Task Api_reads_settings_changed_by_legacy()
    {
        await using var legacy = new LegacyFactory(infra);
        await using var api = new ApiFactory(infra);
        var cookie = await legacy.SignInAsync();
        using var legacyClient = legacy.CreateHttpsClient();
        using var apiClient = api.CreateHttpsClient();
        // Portal.Api reads first, so its cache holds version 1 before the change.
        var first = await GetSettingsFromApiAsync(apiClient, cookie);
        Assert.Equal(1, first.GetProperty("version").GetInt32());

        await PutJsonAsync(legacyClient, "/api/me/settings/portfolio", new { portfolioId = 2 });
        var settings = await GetSettingsFromApiAsync(apiClient, cookie);

        Assert.Equal(2, settings.GetProperty("portfolio").GetProperty("id").GetInt32());
        Assert.Equal(2, settings.GetProperty("version").GetInt32());
    }

    private static async Task<JsonElement> GetSettingsFromApiAsync(HttpClient client, string cookie)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/me/settings");
        request.Headers.Add("Cookie", $"{SessionDefaults.CookieName}={cookie}");
        var response = await client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
    }
}
