using System.Net;
using Microsoft.AspNetCore.Authentication;
using Npgsql;
using SessionPoc.Session;
using SessionPoc.Settings;
using SessionPoc.Tests.Support;
using StackExchange.Redis;

namespace SessionPoc.Tests;

/// <summary>The OIDC callback with a fake IdP: the real handler, code redemption and token validation, then our TokenValidated and TicketReceived steps.</summary>
[Collection(InfraCollection.Name)]
public sealed class OidcLoginTests(InfraFixture infra) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IConnectionMultiplexer _redis = null!;

    public async ValueTask InitializeAsync() => _redis = await ConnectionMultiplexer.ConnectAsync(infra.RedisConnectionString);

    public async ValueTask DisposeAsync() => await _redis.DisposeAsync();

    private IDatabase Redis => _redis.GetDatabase();

    private async Task<AuthenticationTicket?> StoredTicketAsync(string key)
    {
        byte[]? bytes = await Redis.StringGetAsync(SessionDefaults.TicketKeyPrefix + key);
        return bytes is null ? null : TicketSerializer.Default.Deserialize(bytes);
    }

    [Fact]
    public async Task Login_puts_only_the_portal_user_in_the_ticket()
    {
        await using var legacy = new LegacyFactory(infra);
        using var client = legacy.CreateHttpsClient();
        var login = await legacy.StartLoginAsync(client, "customers");

        var response = await legacy.FinishLoginAsync(client, login, "carl", "Carl Lund");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/companies", response.Headers.Location!.OriginalString);
        var ticket = await StoredTicketAsync(legacy.SessionKeyOf(legacy.AuthCookie!));
        Assert.Equal(
            [("sub", "customers:carl"), ("name", "Carl Lund"), ("idp", "customers")],
            ticket!.Principal.Claims.Select(c => (c.Type, c.Value)));
        // The settings are in Postgres instead: first portfolio, Simple, version 1. No test changes carl's settings.
        Assert.Equal(new UserSettings(1, UserMode.Simple, 1), await StoredSettings.RowAsync(infra, "customers:carl"));
    }

    [Fact]
    public async Task Login_on_ticket_storage_puts_the_settings_in_the_ticket()
    {
        await using var legacy = new LegacyFactory(infra, storage: "Ticket");
        using var client = legacy.CreateHttpsClient();
        var login = await legacy.StartLoginAsync(client, "customers");

        var response = await legacy.FinishLoginAsync(client, login, "carl", "Carl Lund");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/companies", response.Headers.Location!.OriginalString);
        var ticket = await StoredTicketAsync(legacy.SessionKeyOf(legacy.AuthCookie!));
        Assert.Equal(
            [
                ("sub", "customers:carl"), ("name", "Carl Lund"), ("idp", "customers"),
                ("portfolio_id", "1"), ("mode", "Simple"),
            ],
            ticket!.Principal.Claims.Select(c => (c.Type, c.Value)));
    }

    [Fact]
    public async Task Login_without_portfolio_goes_home_with_message_and_no_session()
    {
        await using var legacy = new LegacyFactory(infra);
        using var client = legacy.CreateHttpsClient();
        var login = await legacy.StartLoginAsync(client, "staff");

        var response = await legacy.FinishLoginAsync(client, login, "nobody", "No Body");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/?error=noportfolio", response.Headers.Location!.OriginalString);
        Assert.Null(legacy.AuthCookie);
        var home = await (await client.GetAsync("/?error=noportfolio", Ct)).Content.ReadAsStringAsync(Ct);
        Assert.Contains("Your account has no portfolio yet.", home);
    }

    [Fact]
    public async Task Second_login_in_another_tab_ends_the_first_session_and_starts_a_new_one()
    {
        await using var legacy = new LegacyFactory(infra);
        using var client = legacy.CreateHttpsClient();
        // Two tabs, both signed out, both start a login before either finishes.
        var annaTab = await legacy.StartLoginAsync(client, "staff");
        var carlTab = await legacy.StartLoginAsync(client, "customers");
        await legacy.FinishLoginAsync(client, annaTab, "anna", "Anna Berg");
        var annaKey = legacy.SessionKeyOf(legacy.AuthCookie!);

        var response = await legacy.FinishLoginAsync(client, carlTab, "carl", "Carl Lund");

        // The old cookie is deleted first, then the new one is set: the browser keeps the last one.
        var authCookies = response.Headers.GetValues("Set-Cookie").Where(c => c.StartsWith(SessionDefaults.CookieName + "=")).ToList();
        Assert.Equal(2, authCookies.Count);
        Assert.StartsWith(SessionDefaults.CookieName + "=;", authCookies[0]);
        var carlKey = legacy.SessionKeyOf(legacy.AuthCookie!);
        Assert.NotEqual(annaKey, carlKey);
        Assert.Null(await StoredTicketAsync(annaKey));
        Assert.Equal("customers:carl", (await StoredTicketAsync(carlKey))!.Principal.FindFirst("sub")!.Value);
    }

    [Fact]
    public async Task Login_that_fails_after_the_id_token_is_accepted_keeps_the_live_session()
    {
        await using var legacy = new LegacyFactory(infra);
        using var client = legacy.CreateHttpsClient();
        // One tab starts a login; meanwhile another tab is signed in.
        var carlTab = await legacy.StartLoginAsync(client, "customers");
        var annaKey = legacy.SessionKeyOf(await legacy.SignInAsync());
        legacy.Idp.SendWrongAtHash = true;

        var response = await legacy.FinishLoginAsync(client, carlTab, "carl", "Carl Lund");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/?error=signin", response.Headers.Location!.OriginalString);
        Assert.NotNull(legacy.AuthCookie);
        Assert.Equal(annaKey, legacy.SessionKeyOf(legacy.AuthCookie));
        Assert.Equal("staff:anna", (await StoredTicketAsync(annaKey))?.Principal.FindFirst("sub")?.Value);
    }
}
