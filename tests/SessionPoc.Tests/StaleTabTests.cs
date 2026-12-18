using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;
using SessionPoc.Session;
using SessionPoc.Tests.Support;

namespace SessionPoc.Tests;

/// <summary>
/// Two tabs: one changes the portfolio, the other still shows the old one and searches. Every search carries the
/// portfolio id its page was rendered with; RenderedPortfolioGuard compares it with the current one. Separate storage.
/// The settings are changed through Legacy.Mvc's JSON endpoint, as the SPA does it.
/// </summary>
[Collection(InfraCollection.Name)]
public sealed partial class StaleTabTests(InfraFixture infra)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Notice = "The portfolio was changed in another tab. You are now looking at";

    [GeneratedRegex("""name="__RequestVerificationToken" type="hidden" value="([^"]+)" """)]
    private static partial Regex AntiforgeryField();

    [GeneratedRegex("""<input type="hidden" name="portfolioId" value="(\d+)">""")]
    private static partial Regex PortfolioField();

    private static async Task ChangePortfolioAsync(LegacyFactory legacy, int portfolioId)
    {
        using var client = legacy.CreateHttpsClient();
        var response = await client.PutAsJsonAsync("/api/me/settings/portfolio", new { portfolioId }, Ct);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private static Task<HttpResponseMessage> ApiSearchAsync(HttpClient client, string cookie, string q, string? renderedId)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"/api/companies?q={q}");
        request.Headers.Add("Cookie", $"{SessionDefaults.CookieName}={cookie}");
        if (renderedId is not null)
            request.Headers.Add("X-Portfolio-Id", renderedId);
        return client.SendAsync(request, Ct);
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;

    private static string[] CompanyNames(JsonElement search) =>
        search.GetProperty("companies").EnumerateArray().Select(c => c.GetProperty("name").GetString()!).ToArray();

    private static string HiddenPortfolioId(string html) => PortfolioField().Match(html).Groups[1].Value;

    [Fact]
    public async Task Api_search_with_the_current_portfolio_id_answers()
    {
        await using var legacy = new LegacyFactory(infra);
        await using var api = new ApiFactory(infra);
        var cookie = await legacy.SignInAsync(portfolio: 1);
        using var client = api.CreateHttpsClient();

        var response = await ApiSearchAsync(client, cookie, "ik", "1");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var search = await JsonAsync(response);
        Assert.Equal(1, search.GetProperty("portfolio").GetProperty("id").GetInt32());
        Assert.Equal("Retail", search.GetProperty("portfolio").GetProperty("name").GetString());
        Assert.Equal(["IKEA"], CompanyNames(search));
    }

    [Fact]
    public async Task Api_search_without_an_id_is_not_checked()
    {
        await using var legacy = new LegacyFactory(infra);
        await using var api = new ApiFactory(infra);
        var cookie = await legacy.SignInAsync(portfolio: 1);
        await ChangePortfolioAsync(legacy, 2);
        using var client = api.CreateHttpsClient();

        var response = await ApiSearchAsync(client, cookie, "vo", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var search = await JsonAsync(response);
        Assert.Equal(2, search.GetProperty("portfolio").GetProperty("id").GetInt32());
        Assert.Equal(["Volvo"], CompanyNames(search));
    }

    [Fact]
    public async Task Api_search_from_a_stale_tab_is_409()
    {
        await using var legacy = new LegacyFactory(infra);
        await using var api = new ApiFactory(infra);
        var cookie = await legacy.SignInAsync(portfolio: 1);
        await ChangePortfolioAsync(legacy, 2);
        using var client = api.CreateHttpsClient();

        var response = await ApiSearchAsync(client, cookie, "vo", "1");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = await JsonAsync(response);
        Assert.Equal("portfolio_changed", body.GetProperty("reason").GetString());
        Assert.Equal(2, body.GetProperty("portfolio").GetProperty("id").GetInt32());
        Assert.Equal("Automotive", body.GetProperty("portfolio").GetProperty("name").GetString());
        Assert.False(body.TryGetProperty("companies", out _));
    }

    [Fact]
    public async Task Legacy_search_from_a_stale_tab_shows_the_notice()
    {
        await using var legacy = new LegacyFactory(infra);
        await legacy.SignInAsync(portfolio: 1);
        await ChangePortfolioAsync(legacy, 2);
        using var client = legacy.CreateHttpsClient();

        var response = await client.GetAsync("/companies?q=vo&portfolioId=1", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync(Ct);
        Assert.Contains($"{Notice} Automotive.", html);
        Assert.Contains("Volvo", html);
        Assert.Contains("value=\"vo\"", html);
        Assert.Equal("2", HiddenPortfolioId(html));
    }

    [Fact]
    public async Task Legacy_search_with_the_current_id_has_no_notice()
    {
        await using var legacy = new LegacyFactory(infra);
        await legacy.SignInAsync(portfolio: 1);
        using var client = legacy.CreateHttpsClient();

        var html = await client.GetStringAsync("/companies?q=ik&portfolioId=1", Ct);

        Assert.DoesNotContain(Notice, html);
        Assert.Contains("IKEA", html);
        Assert.Equal("1", HiddenPortfolioId(html));
    }

    [Fact]
    public async Task Search_with_a_non_numeric_id_is_a_mismatch()
    {
        await using var legacy = new LegacyFactory(infra);
        await using var api = new ApiFactory(infra);
        var cookie = await legacy.SignInAsync(portfolio: 1);
        using var apiClient = api.CreateHttpsClient();
        using var legacyClient = legacy.CreateHttpsClient();

        var apiResponse = await ApiSearchAsync(apiClient, cookie, "", "abc");
        var html = await legacyClient.GetStringAsync("/companies?q=&portfolioId=abc", Ct);

        Assert.Equal(HttpStatusCode.Conflict, apiResponse.StatusCode);
        Assert.Equal("portfolio_changed", (await JsonAsync(apiResponse)).GetProperty("reason").GetString());
        Assert.Contains($"{Notice} Retail.", html);
    }

    [Fact]
    public async Task Suggestion_from_a_stale_tab_is_saved()
    {
        await using var legacy = new LegacyFactory(infra);
        await legacy.SignInAsync(portfolio: 1);
        using var client = legacy.CreateHttpsClient();
        // The tab renders its page while the portfolio is still 1; then another tab changes it.
        var stalePage = await client.GetStringAsync("/companies", Ct);
        await ChangePortfolioAsync(legacy, 2);
        var body = $"Add Saab ({Guid.NewGuid()})";

        var response = await client.PostAsync("/suggestions", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["body"] = body,
            ["__RequestVerificationToken"] = AntiforgeryField().Match(stalePage).Groups[1].Value,
        }), Ct);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        await using (var db = NpgsqlDataSource.Create(infra.PostgresConnectionString))
        await using (var cmd = db.CreateCommand("select count(*) from suggestions where body = @body"))
        {
            cmd.Parameters.AddWithValue("body", body);
            Assert.Equal(1L, await cmd.ExecuteScalarAsync(Ct));
        }
        var page = await client.GetStringAsync(response.Headers.Location!.OriginalString, Ct);
        Assert.Contains("Thanks, your suggestion was sent.", page);
        Assert.DoesNotContain(Notice, page);
    }

    [Fact]
    public async Task Search_that_started_before_the_change_answers_for_the_portfolio_it_checked()
    {
        await using var legacy = new LegacyFactory(infra);
        await legacy.SignInAsync(portfolio: 1);
        using var client = legacy.CreateHttpsClient();

        // Held after it has read its settings (portfolio 1), so the guard and the query both see 1.
        var request = new HttpRequestMessage(HttpMethod.Get, "/companies?q=&portfolioId=1");
        request.Headers.Add(RequestGate.Header, "hold");
        var held = client.SendAsync(request, Ct);
        await legacy.Gate.WaitUntilTicketReadAsync();
        await ChangePortfolioAsync(legacy, 2);
        legacy.Gate.Release();
        var response = await held.WaitAsync(RequestGate.Timeout, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(Notice, html);
        Assert.Contains("IKEA", html);
        Assert.DoesNotContain("Volvo", html);
        Assert.Equal("1", HiddenPortfolioId(html));

        var next = await client.GetStringAsync("/companies?q=&portfolioId=1", Ct);
        Assert.Contains($"{Notice} Automotive.", next);
        Assert.Contains("Volvo", next);
    }
}
