using System.Net;
using System.Text.RegularExpressions;
using System.Web;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using SessionPoc.Legacy.Controllers;
using SessionPoc.Session;
using SessionPoc.Tests.Support;
using StackExchange.Redis;

namespace SessionPoc.Tests;

[Collection(InfraCollection.Name)]
public sealed partial class LegacyTests(InfraFixture infra)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<string> HtmlAsync(HttpResponseMessage response) => response.Content.ReadAsStringAsync(Ct);

    [GeneratedRegex("""name="__RequestVerificationToken" type="hidden" value="([^"]+)" """)]
    private static partial Regex AntiforgeryField();

    private static async Task<HttpResponseMessage> PostFormAsync(HttpClient client, string pageUrl, string url, Dictionary<string, string> fields)
    {
        var page = await HtmlAsync(await client.GetAsync(pageUrl, Ct));
        fields["__RequestVerificationToken"] = AntiforgeryField().Match(page).Groups[1].Value;
        return await client.PostAsync(url, new FormUrlEncodedContent(fields), Ct);
    }

    private async Task<long> CountSuggestionsAsync(string? body = null)
    {
        await using var db = NpgsqlDataSource.Create(infra.PostgresConnectionString);
        await using var cmd = db.CreateCommand("select count(*) from suggestions where @body::text is null or body = @body");
        cmd.Parameters.AddWithValue("body", (object?)body ?? DBNull.Value);
        return (long)(await cmd.ExecuteScalarAsync(Ct))!;
    }

    private static string StateRedirectUri(LegacyFactory legacy, Uri authorizeUrl)
    {
        var state = HttpUtility.ParseQueryString(authorizeUrl.Query)["state"];
        var options = legacy.Services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get("staff");
        return options.StateDataFormat.Unprotect(state)!.RedirectUri!;
    }

    [Fact]
    public async Task Companies_page_has_portfolio_and_mode_controls()
    {
        await using var legacy = new LegacyFactory(infra);
        await legacy.SignInAsync();
        using var client = legacy.CreateHttpsClient();

        var html = await HtmlAsync(await client.GetAsync("/companies", Ct));

        // One form per control, each with a token; a button per value; the current one is pressed.
        var portfolioForm = Regex.Match(html, """<form[^>]*action="/settings/portfolio"[^>]*>.*?</form>""", RegexOptions.Singleline).Value;
        var modeForm = Regex.Match(html, """<form[^>]*action="/settings/mode"[^>]*>.*?</form>""", RegexOptions.Singleline).Value;
        Assert.Contains("method=\"post\"", portfolioForm);
        Assert.Contains("method=\"post\"", modeForm);
        Assert.Matches(AntiforgeryField(), portfolioForm);
        Assert.Matches(AntiforgeryField(), modeForm);
        Assert.Equal(["1:true", "2:false"], PressedButtons(portfolioForm, "portfolioId"));
        Assert.Equal(["Simple:true", "Advanced:false"], PressedButtons(modeForm, "mode"));
        Assert.Contains("Retail", portfolioForm);
        Assert.Contains("Automotive", portfolioForm);
    }

    private static string[] PressedButtons(string form, string field) =>
        Regex.Matches(form, $"""<button[^>]*name="{field}"[^>]*>""")
            .Select(m => Regex.Match(m.Value, @"value=""([^""]+)""").Groups[1].Value + ":" + Regex.Match(m.Value, @"aria-pressed=""(\w+)""").Groups[1].Value)
            .ToArray();

    [Fact]
    public async Task Companies_page_shows_user_portfolio_mode_and_search()
    {
        await using var legacy = new LegacyFactory(infra);
        await legacy.SignInAsync();
        using var client = legacy.CreateHttpsClient();

        var response = await client.GetAsync("/companies", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await HtmlAsync(response);
        Assert.Contains("Anna Berg", html);
        Assert.Contains("Retail", html);
        Assert.Contains("Simple", html);
        Assert.Contains("""name="q" """.Trim(), html);
        Assert.Contains("IKEA", html);
        Assert.Contains("Zalando", html);
    }

    [Fact]
    public async Task Search_filters_results()
    {
        await using var legacy = new LegacyFactory(infra);
        await legacy.SignInAsync();
        using var client = legacy.CreateHttpsClient();

        var html = await HtmlAsync(await client.GetAsync("/companies?q=ik", Ct));

        Assert.Contains("IKEA", html);
        Assert.DoesNotContain("Zalando", html);
    }

    [Fact]
    public async Task Signed_out_companies_goes_to_sign_in_choice_keeping_return_url()
    {
        await using var legacy = new LegacyFactory(infra);
        using var client = legacy.CreateHttpsClient();

        var response = await client.GetAsync("/companies?q=ik", Ct);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/", response.Headers.Location!.AbsolutePath);
        Assert.Equal("/companies?q=ik", HttpUtility.ParseQueryString(response.Headers.Location.Query)["returnUrl"]);
    }

    [Fact]
    public async Task Sign_in_choice_passes_return_url_to_both_logins()
    {
        await using var legacy = new LegacyFactory(infra);
        using var client = legacy.CreateHttpsClient();

        var html = await HtmlAsync(await client.GetAsync("/?returnUrl=%2Fcompanies%3Fq%3Dik", Ct));

        Assert.Contains("href=\"/login/staff?returnUrl=%2Fcompanies%3Fq%3Dik\"", html);
        Assert.Contains("href=\"/login/customers?returnUrl=%2Fcompanies%3Fq%3Dik\"", html);
    }

    [Fact]
    public async Task Signed_in_sign_in_choice_goes_to_companies()
    {
        await using var legacy = new LegacyFactory(infra);
        await legacy.SignInAsync();
        using var client = legacy.CreateHttpsClient();

        var response = await client.GetAsync("/", Ct);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/companies", response.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Unknown_idp_is_404()
    {
        await using var legacy = new LegacyFactory(infra);
        using var client = legacy.CreateHttpsClient();

        var response = await client.GetAsync("/login/google", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Login_redirects_to_the_idp_with_the_local_return_url()
    {
        await using var legacy = new LegacyFactory(infra);
        using var client = legacy.CreateHttpsClient();

        var response = await client.GetAsync("/login/staff?returnUrl=%2Fcompanies%3Fq%3Dik", Ct);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var location = response.Headers.Location!;
        Assert.Equal(LegacyFactory.IdpOrigin + "/auth", location.GetLeftPart(UriPartial.Path));
        var query = HttpUtility.ParseQueryString(location.Query);
        Assert.Equal("code", query["response_type"]);
        Assert.Equal("S256", query["code_challenge_method"]);
        Assert.Equal("https://localhost/signin-staff", query["redirect_uri"]);
        Assert.Equal("/companies?q=ik", StateRedirectUri(legacy, location));
    }

    [Theory]
    [InlineData("https://evil.test/")]
    [InlineData("//evil.test/")]
    [InlineData("/\\evil.test/")]
    public async Task External_return_url_is_ignored(string returnUrl)
    {
        await using var legacy = new LegacyFactory(infra);
        using var client = legacy.CreateHttpsClient();
        var url = "/login/staff?returnUrl=" + Uri.EscapeDataString(returnUrl);

        var signedOut = await client.GetAsync(url, Ct);
        await legacy.SignInAsync();
        var signedIn = await client.GetAsync(url, Ct);

        Assert.Equal("/companies", StateRedirectUri(legacy, signedOut.Headers.Location!));
        Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);
        Assert.Equal("/companies", signedIn.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Signed_in_login_does_not_start_a_second_login()
    {
        await using var legacy = new LegacyFactory(infra);
        await legacy.SignInAsync();
        using var client = legacy.CreateHttpsClient();

        var response = await client.GetAsync("/login/customers?returnUrl=%2Fcompanies%3Fq%3Dik", Ct);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/companies?q=ik", response.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Failed_signin_shows_message()
    {
        await using var legacy = new LegacyFactory(infra);
        using var client = legacy.CreateHttpsClient();
        var authorize = (await client.GetAsync("/login/staff", Ct)).Headers.Location!;
        var state = HttpUtility.ParseQueryString(authorize.Query)["state"]!;

        // What Keycloak sends back when the user cancels.
        var callback = await client.GetAsync($"/signin-staff?error=access_denied&state={Uri.EscapeDataString(state)}", Ct);

        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        Assert.Equal("/?error=signin", callback.Headers.Location!.OriginalString);
        var html = await HtmlAsync(await client.GetAsync("/?error=signin", Ct));
        Assert.Contains("Sign-in did not complete. Please try again.", html);
        Assert.Null(legacy.AuthCookie);
    }

    [Fact]
    public async Task Suggestion_is_saved()
    {
        await using var legacy = new LegacyFactory(infra);
        await legacy.SignInAsync();
        using var client = legacy.CreateHttpsClient();
        var body = $"Add Saab ({Guid.NewGuid()})";

        var response = await PostFormAsync(client, "/companies", "/suggestions", new() { ["body"] = body });

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(1, await CountSuggestionsAsync(body));
        var page = await HtmlAsync(await client.GetAsync(response.Headers.Location!.OriginalString, Ct));
        Assert.Contains("Thanks, your suggestion was sent.", page);
    }

    [Theory]
    [InlineData(0, "Write a suggestion before sending it.")]
    [InlineData(201, "Keep the suggestion to 200 characters or fewer.")]
    public async Task Invalid_suggestion_shows_message_and_saves_nothing(int length, string message)
    {
        await using var legacy = new LegacyFactory(infra);
        await legacy.SignInAsync();
        using var client = legacy.CreateHttpsClient();
        var before = await CountSuggestionsAsync();

        var response = await PostFormAsync(client, "/companies", "/suggestions", new() { ["body"] = new string('x', length) });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(message, await HtmlAsync(response));
        Assert.Equal(before, await CountSuggestionsAsync());
    }

    [Fact]
    public async Task Suggestion_of_200_characters_with_a_line_break_is_saved()
    {
        await using var legacy = new LegacyFactory(infra);
        await legacy.SignInAsync();
        using var client = legacy.CreateHttpsClient();
        // A browser counts the line break as one character for maxlength, but submits it as CRLF.
        var tag = Guid.NewGuid().ToString("N");
        var firstLine = tag + new string('x', 99 - tag.Length);
        var typed = firstLine + "\n" + new string('y', 100);
        Assert.Equal(CompaniesController.MaxSuggestionLength, typed.Length);

        var response = await PostFormAsync(client, "/companies", "/suggestions", new() { ["body"] = typed.Replace("\n", "\r\n") });

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(1, await CountSuggestionsAsync(typed));
    }

    [Fact]
    public async Task Suggestion_without_antiforgery_token_is_rejected()
    {
        await using var legacy = new LegacyFactory(infra);
        await legacy.SignInAsync();
        using var client = legacy.CreateHttpsClient();

        var response = await client.PostAsync("/suggestions", new FormUrlEncodedContent(new Dictionary<string, string> { ["body"] = "x" }), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Logout_ends_the_session_and_goes_to_the_idp_with_client_id()
    {
        await using var legacy = new LegacyFactory(infra);
        var key = legacy.SessionKeyOf(await legacy.SignInAsync());
        using var client = legacy.CreateHttpsClient();

        var response = await PostFormAsync(client, "/logout", "/logout", []);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var location = response.Headers.Location!;
        Assert.Equal(LegacyFactory.IdpOrigin + "/logout", location.GetLeftPart(UriPartial.Path));
        var query = HttpUtility.ParseQueryString(location.Query);
        Assert.Equal("portal", query["client_id"]);
        Assert.Equal("https://localhost/signout-callback-staff", query["post_logout_redirect_uri"]);
        Assert.Null(legacy.AuthCookie);
        await using var redis = await ConnectionMultiplexer.ConnectAsync(infra.RedisConnectionString);
        Assert.False(await redis.GetDatabase().KeyExistsAsync(SessionDefaults.TicketKeyPrefix + key));
    }

    private async Task DeleteSessionAsync(LegacyFactory legacy)
    {
        await using var redis = await ConnectionMultiplexer.ConnectAsync(infra.RedisConnectionString);
        await redis.GetDatabase().KeyDeleteAsync(SessionDefaults.TicketKeyPrefix + legacy.SessionKeyOf(legacy.AuthCookie!));
    }

    [Fact]
    public async Task Logout_after_the_session_is_gone_goes_home()
    {
        await using var legacy = new LegacyFactory(infra);
        await legacy.SignInAsync();
        using var client = legacy.CreateHttpsClient();
        var page = await HtmlAsync(await client.GetAsync("/logout", Ct));
        await DeleteSessionAsync(legacy);

        var response = await client.PostAsync("/logout", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = AntiforgeryField().Match(page).Groups[1].Value,
        }), Ct);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/", response.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Logout_with_a_bad_antiforgery_token_goes_to_the_confirm_page_and_keeps_the_session()
    {
        await using var legacy = new LegacyFactory(infra);
        var key = legacy.SessionKeyOf(await legacy.SignInAsync());
        using var client = legacy.CreateHttpsClient();
        await client.GetAsync("/logout", Ct);

        // A stale tab: its token belongs to the previous user (or is otherwise invalid).
        var response = await client.PostAsync("/logout", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = "not-a-token",
        }), Ct);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/logout", response.Headers.Location!.OriginalString);
        await using var redis = await ConnectionMultiplexer.ConnectAsync(infra.RedisConnectionString);
        Assert.True(await redis.GetDatabase().KeyExistsAsync(SessionDefaults.TicketKeyPrefix + key));
        var confirm = await client.GetAsync("/logout", Ct);
        Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);
        Assert.Matches(AntiforgeryField(), await HtmlAsync(confirm));
    }

    [Theory]
    [InlineData("/signout-staff")]
    [InlineData("/signout-customers")]
    [InlineData("/signout-oidc")]
    public async Task Cross_site_get_to_a_remote_signout_path_keeps_the_session(string path)
    {
        await using var legacy = new LegacyFactory(infra);
        var key = legacy.SessionKeyOf(await legacy.SignInAsync());
        using var client = legacy.CreateHttpsClient();

        await client.GetAsync(path, Ct);

        await using var redis = await ConnectionMultiplexer.ConnectAsync(infra.RedisConnectionString);
        Assert.True(await redis.GetDatabase().KeyExistsAsync(SessionDefaults.TicketKeyPrefix + key));
        Assert.NotNull(legacy.AuthCookie);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/companies", Ct)).StatusCode);
    }

    [Fact]
    public async Task Suggestion_after_the_session_is_gone_goes_home_without_return_url()
    {
        await using var legacy = new LegacyFactory(infra);
        await legacy.SignInAsync();
        using var client = legacy.CreateHttpsClient();
        var page = await HtmlAsync(await client.GetAsync("/companies", Ct));
        await DeleteSessionAsync(legacy);
        var body = $"Lost ({Guid.NewGuid()})";

        var response = await client.PostAsync("/suggestions", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["body"] = body,
            ["__RequestVerificationToken"] = AntiforgeryField().Match(page).Groups[1].Value,
        }), Ct);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/", response.Headers.Location!.OriginalString);
        Assert.Equal(0, await CountSuggestionsAsync(body));
    }

    [Fact]
    public async Task Companies_with_a_portfolio_not_the_users_own_is_403()
    {
        await using var legacy = new LegacyFactory(infra);
        await legacy.SignInAsync(portfolio: 99);
        using var client = legacy.CreateHttpsClient();

        var response = await client.GetAsync("/companies", Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Null(response.Headers.Location);
        var html = await HtmlAsync(response);
        Assert.Contains("This portfolio is no longer yours, so its companies cannot be shown.", html);
        Assert.Contains("action=\"/logout\"", html);
        Assert.Contains("Portfolio Desk", html);
    }

    [Fact]
    public async Task Suggestion_with_a_portfolio_not_the_users_own_is_403_with_a_page_and_saves_nothing()
    {
        await using var legacy = new LegacyFactory(infra);
        await legacy.SignInAsync(portfolio: 99);
        using var client = legacy.CreateHttpsClient();
        var body = $"Not mine ({Guid.NewGuid()})";

        var response = await PostFormAsync(client, "/companies", "/suggestions", new() { ["body"] = body });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("This portfolio is no longer yours", await HtmlAsync(response));
        Assert.Equal(0, await CountSuggestionsAsync(body));
    }

    [Fact]
    public async Task Pages_link_the_shared_stylesheet()
    {
        await using var legacy = new LegacyFactory(infra);
        using var client = legacy.CreateHttpsClient();

        var html = await HtmlAsync(await client.GetAsync("/", Ct));
        var css = await client.GetAsync("/css/site.css", Ct);

        Assert.Contains("href=\"/css/site.css", html);
        Assert.Equal(HttpStatusCode.OK, css.StatusCode);
    }
}
