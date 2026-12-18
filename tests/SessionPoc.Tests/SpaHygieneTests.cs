using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using SessionPoc.Session;
using SessionPoc.Settings;
using SessionPoc.Tests.Support;

namespace SessionPoc.Tests;

/// <summary>
/// The contract between the SPA and the API: the CSRF header on every /api/* call through Legacy.Mvc, the __Host- auth
/// cookie, 401/403 instead of login redirects, and the settings endpoint.
/// </summary>
[Collection(InfraCollection.Name)]
public sealed partial class SpaHygieneTests(InfraFixture infra) : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly DirectoryInfo _webRoot = Directory.CreateTempSubdirectory("sessionpoc-wwwroot-");

    public void Dispose() => _webRoot.Delete(recursive: true);

    [GeneratedRegex("""name="__RequestVerificationToken" type="hidden" value="([^"]+)" """)]
    private static partial Regex AntiforgeryField();

    private static async Task<HttpResponseMessage> PostFormAsync(HttpClient client, string pageUrl, string url, Dictionary<string, string> fields)
    {
        var page = await client.GetStringAsync(pageUrl, Ct);
        fields["__RequestVerificationToken"] = AntiforgeryField().Match(page).Groups[1].Value;
        return await client.PostAsync(url, new FormUrlEncodedContent(fields), Ct);
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;

    private static string[] PropertyNames(JsonElement element) => element.EnumerateObject().Select(p => p.Name).ToArray();

    /// <summary>Portal.Api on a real Kestrel port, so Legacy.Mvc's proxy can reach it over HTTP.</summary>
    private static string StartOnKestrel(ApiFactory api)
    {
        api.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        api.StartServer();
        return api.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
    }

    private static Task<HttpResponseMessage> PutPortfolioAsync(HttpClient client, int portfolioId) =>
        client.PutAsJsonAsync("/api/me/settings/portfolio", new { portfolioId }, Ct);

    private static async Task AssertCsrfRejectedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("csrf_header_required", (await JsonAsync(response)).GetProperty("reason").GetString());
    }

    [Fact]
    public async Task Api_request_without_the_header_is_400()
    {
        await using var api = new ApiFactory(infra);
        await using var legacy = new LegacyFactory(infra, apiAddress: StartOnKestrel(api));
        using var signedOut = legacy.CreateHttpsClient(csrfHeader: false);

        // Signed out: 400, not 401. The header is checked before anything that depends on the session.
        await AssertCsrfRejectedAsync(await signedOut.GetAsync("/api/me", Ct));

        await legacy.SignInAsync();
        var before = await StoredSettings.RowAsync(infra);
        using var client = legacy.CreateHttpsClient(csrfHeader: false);

        await AssertCsrfRejectedAsync(await client.GetAsync("/api/me", Ct));
        await AssertCsrfRejectedAsync(await PutPortfolioAsync(client, 2));
        Assert.Equal(before, await StoredSettings.RowAsync(infra));
    }

    [Fact]
    public async Task Api_request_with_the_header_passes()
    {
        await using var api = new ApiFactory(infra);
        await using var legacy = new LegacyFactory(infra, apiAddress: StartOnKestrel(api));
        await legacy.SignInAsync();
        using var client = legacy.CreateHttpsClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/me", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await PutPortfolioAsync(client, 2)).StatusCode);
        Assert.Equal(2, (await StoredSettings.RowAsync(infra))!.PortfolioId);
    }

    [Fact]
    public async Task Legacy_pages_do_not_need_the_header()
    {
        await using var legacy = new LegacyFactory(infra);
        await legacy.SignInAsync();
        using var client = legacy.CreateHttpsClient(csrfHeader: false);

        var page = await client.GetAsync("/companies", Ct);
        var suggestion = await PostFormAsync(client, "/companies", "/suggestions", new() { ["body"] = "No header needed" });

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, suggestion.StatusCode);
    }

    /// <summary>The auth cookie's Set-Cookie header, its attributes lower-cased (name=value left out).</summary>
    private static string[] AuthCookieAttributes(HttpResponseMessage response)
    {
        var header = Assert.Single(response.Headers.GetValues("Set-Cookie"), c => c.StartsWith(SessionDefaults.CookieName + "="));
        return header.Split(';').Skip(1).Select(a => a.Trim().ToLowerInvariant()).ToArray();
    }

    private static void AssertHostCookie(string[] attributes)
    {
        Assert.Contains("secure", attributes);
        Assert.Contains("httponly", attributes);
        Assert.Contains("samesite=lax", attributes);
        Assert.Contains("path=/", attributes);
        Assert.DoesNotContain(attributes, a => a.StartsWith("domain"));
    }

    [Fact]
    public async Task Auth_cookie_has_the_host_prefix_and_its_attributes()
    {
        Assert.Equal("__Host-portal.auth", SessionDefaults.CookieName);
        var clock = new TestClock();
        await using var legacy = new LegacyFactory(infra, clock);
        using var client = legacy.CreateHttpsClient();

        var signIn = await client.PostAsync("/_test/signin", null, Ct);
        AssertHostCookie(AuthCookieAttributes(signIn));
        // The test client's cookie jar keeps the prefixed cookie and sends it back.
        Assert.NotNull(legacy.AuthCookie);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/companies", Ct)).StatusCode);

        clock.Advance(TimeSpan.FromMinutes(16));
        var renewal = await client.GetAsync("/companies", Ct);
        AssertHostCookie(AuthCookieAttributes(renewal));

        var logout = await PostFormAsync(client, "/logout", "/logout", []);
        var deleting = AuthCookieAttributes(logout);
        AssertHostCookie(deleting);
        Assert.Contains(deleting, a => a.StartsWith("expires=thu, 01 jan 1970"));
        Assert.Null(legacy.AuthCookie);
    }

    public static TheoryData<string, string> ApiCalls => new()
    {
        { "GET", "/api/me" },
        { "GET", "/api/companies" },
        { "GET", "/api/me/settings" },
        { "PUT", "/api/me/settings/mode" },
    };

    private static Task<HttpResponseMessage> CallAsync(HttpClient client, string method, string url) =>
        method == "PUT" ? client.PutAsJsonAsync(url, new { mode = "Advanced" }, Ct) : client.GetAsync(url, Ct);

    [Theory]
    [MemberData(nameof(ApiCalls))]
    public async Task Api_signed_out_is_401_not_a_redirect_to_login(string method, string url)
    {
        await using var api = new ApiFactory(infra);
        await using var legacy = new LegacyFactory(infra, apiAddress: StartOnKestrel(api));
        using var client = legacy.CreateHttpsClient();

        var response = await CallAsync(client, method, url);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Theory]
    [InlineData("/api/me")]
    [InlineData("/api/companies")]
    [InlineData("/api/me/settings")]
    public async Task Api_foreign_portfolio_is_403_not_a_redirect_to_login(string url)
    {
        await using var api = new ApiFactory(infra);
        await using var legacy = new LegacyFactory(infra, apiAddress: StartOnKestrel(api));
        using var client = legacy.CreateHttpsClient();
        await legacy.SignInAsync(portfolio: 99);

        var response = await CallAsync(client, "GET", url);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task Unknown_api_path_is_404_not_the_spa()
    {
        var app = _webRoot.CreateSubdirectory("app");
        File.WriteAllText(Path.Combine(app.FullName, "index.html"), "<!doctype html><title>SPA index</title>");
        await using var api = new ApiFactory(infra);
        await using var legacy = new LegacyFactory(infra, apiAddress: StartOnKestrel(api), webRoot: _webRoot.FullName);
        await legacy.SignInAsync();
        using var client = legacy.CreateHttpsClient();

        var response = await client.GetAsync("/api/no-such-thing", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.DoesNotContain("SPA index", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Settings_endpoint_has_the_documented_shape()
    {
        await using var api = new ApiFactory(infra);
        await using var legacy = new LegacyFactory(infra, apiAddress: StartOnKestrel(api));
        await legacy.SignInAsync();
        using var client = legacy.CreateHttpsClient();

        var settings = await JsonAsync(await client.GetAsync("/api/me/settings", Ct));

        Assert.Equal(["portfolio", "portfolios", "mode", "version"], PropertyNames(settings));
        Assert.Equal(["id", "name"], PropertyNames(settings.GetProperty("portfolio")));
        Assert.Equal(1, settings.GetProperty("portfolio").GetProperty("id").GetInt32());
        Assert.Equal("Retail", settings.GetProperty("portfolio").GetProperty("name").GetString());
        var portfolios = settings.GetProperty("portfolios").EnumerateArray().ToArray();
        Assert.Equal([1, 2], portfolios.Select(p => p.GetProperty("id").GetInt32()));
        Assert.Equal(["id", "name"], PropertyNames(portfolios[0]));
        Assert.Equal(nameof(UserMode.Simple), settings.GetProperty("mode").GetString());
        Assert.Equal(1, settings.GetProperty("version").GetInt32());
    }

    [Fact]
    public async Task Me_no_longer_carries_settings()
    {
        await using var api = new ApiFactory(infra);
        await using var legacy = new LegacyFactory(infra, apiAddress: StartOnKestrel(api));
        await legacy.SignInAsync();
        using var client = legacy.CreateHttpsClient();

        var me = await JsonAsync(await client.GetAsync("/api/me", Ct));

        Assert.Equal(["name", "idp", "session"], PropertyNames(me));
    }
}
