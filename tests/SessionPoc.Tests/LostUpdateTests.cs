using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Authentication;
using SessionPoc.Session;
using SessionPoc.Settings;
using SessionPoc.Tests.Support;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace SessionPoc.Tests;

/// <summary>
/// Two requests of one session overlap: request B reads the ticket, then request A changes the portfolio, then B
/// finishes. The gate (<see cref="RequestGate"/>) forces this order. Each test asserts the correct result.
/// The storage comes from the environment variable Settings__Storage (default Separate). On Separate all tests pass.
/// On Ticket the first two FAIL on purpose: they show the lost update of Stage 2.
/// Run on Ticket with: Settings__Storage=Ticket dotnet test --filter-trait "Category=Race"
/// </summary>
[Collection(InfraCollection.Name)]
[Trait("Category", "Race")]
public sealed class LostUpdateTests(InfraFixture infra) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string Storage = Environment.GetEnvironmentVariable("Settings__Storage") ?? "Separate";

    private IConnectionMultiplexer _redis = null!;

    public async ValueTask InitializeAsync() => _redis = await ConnectionMultiplexer.ConnectAsync(infra.RedisConnectionString);

    public async ValueTask DisposeAsync() => await _redis.DisposeAsync();

    private async Task<byte[]> StoredTicketBytesAsync(string key) =>
        (byte[])(await _redis.GetDatabase().StringGetAsync(SessionDefaults.TicketKeyPrefix + key))!;

    private LegacyFactory CreateLegacy(TimeProvider? time = null) => new(infra, time, storage: Storage);

    /// <summary>
    /// The stored settings, as the storage keeps them. Ticket: the claims in the ticket. Separate: the Postgres row; then,
    /// after a fresh read through the app (which fills the cache if it is empty), the Redis hash must say the same.
    /// </summary>
    private async Task<UserSettings> StoredSettingsAsync(LegacyFactory legacy, string key)
    {
        if (Storage == "Ticket")
            return TicketUserSettings.FromClaims(TicketSerializer.Default.Deserialize(await StoredTicketBytesAsync(key))!.Principal)!;

        var row = (await StoredSettings.RowAsync(infra))!;
        using var client = legacy.CreateHttpsClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/companies", Ct)).StatusCode);
        Assert.Equal(row, await legacy.Services.GetRequiredService<SettingsCache>().ReadAsync(StoredSettings.Anna));
        return row;
    }

    /// <summary>Starts request B with the gate header and returns once B has read its ticket. B then waits for Release.</summary>
    private static async Task<Task<HttpResponseMessage>> StartHeldAsync(LegacyFactory legacy, HttpClient client, HttpRequestMessage request)
    {
        request.Headers.Add(RequestGate.Header, "hold");
        var response = client.SendAsync(request, Ct);
        await legacy.Gate.WaitUntilTicketReadAsync();
        return response;
    }

    private static async Task<HttpResponseMessage> ReleaseAsync(LegacyFactory legacy, Task<HttpResponseMessage> held)
    {
        legacy.Gate.Release();
        return await held.WaitAsync(RequestGate.Timeout, Ct);
    }

    private static Task<HttpResponseMessage> ChangePortfolioAsync(HttpClient client, int portfolioId) =>
        client.PutAsJsonAsync("/api/me/settings/portfolio", new { portfolioId }, Ct);

    [Fact]
    public async Task Portfolio_change_survives_a_renewal_that_started_before_it()
    {
        var clock = new TestClock();
        await using var legacy = CreateLegacy(clock);
        var key = legacy.SessionKeyOf(await legacy.SignInAsync(portfolio: 1));
        using var client = legacy.CreateHttpsClient();
        clock.Advance(TimeSpan.FromMinutes(16));

        var b = await StartHeldAsync(legacy, client, new HttpRequestMessage(HttpMethod.Get, "/companies"));
        var a = await ChangePortfolioAsync(client, 2);
        Assert.Equal(HttpStatusCode.NoContent, a.StatusCode);
        Assert.Equal(2, (await StoredSettingsAsync(legacy, key)).PortfolioId);
        var bResponse = await ReleaseAsync(legacy, b);

        Assert.Equal(HttpStatusCode.OK, bResponse.StatusCode);
        var portfolio = (await StoredSettingsAsync(legacy, key)).PortfolioId;
        Assert.True(portfolio == 2,
            $"Lost update: Redis says portfolio {portfolio}, expected 2. Request B read the ticket before the change; " +
            $"its renewal wrote that old copy back and put portfolio {portfolio} back.");
    }

    [Fact]
    public async Task Portfolio_change_survives_a_mode_change_that_started_before_it()
    {
        await using var legacy = CreateLegacy();
        var key = legacy.SessionKeyOf(await legacy.SignInAsync(portfolio: 1));
        using var client = legacy.CreateHttpsClient();

        var b = await StartHeldAsync(legacy, client, new HttpRequestMessage(HttpMethod.Put, "/api/me/settings/mode")
        {
            Content = JsonContent.Create(new { mode = "Advanced" }),
        });
        var a = await ChangePortfolioAsync(client, 2);
        Assert.Equal(HttpStatusCode.NoContent, a.StatusCode);
        Assert.Equal(2, (await StoredSettingsAsync(legacy, key)).PortfolioId);
        var bResponse = await ReleaseAsync(legacy, b);

        Assert.Equal(HttpStatusCode.NoContent, bResponse.StatusCode);
        var settings = await StoredSettingsAsync(legacy, key);
        Assert.Equal(UserMode.Advanced, settings.Mode);
        Assert.True(settings.PortfolioId == 2,
            $"Lost update: Redis says portfolio {settings.PortfolioId}, expected 2. Request B read the ticket before the change; " +
            $"its mode change wrote the whole ticket from that old copy and put portfolio {settings.PortfolioId} back.");
    }

    [Fact]
    public async Task Without_a_renewal_the_portfolio_change_survives()
    {
        await using var legacy = CreateLegacy(new TestClock());
        var key = legacy.SessionKeyOf(await legacy.SignInAsync(portfolio: 1));
        using var client = legacy.CreateHttpsClient();

        var b = await StartHeldAsync(legacy, client, new HttpRequestMessage(HttpMethod.Get, "/companies"));
        var a = await ChangePortfolioAsync(client, 2);
        Assert.Equal(HttpStatusCode.NoContent, a.StatusCode);
        Assert.Equal(2, (await StoredSettingsAsync(legacy, key)).PortfolioId);
        var bResponse = await ReleaseAsync(legacy, b);

        Assert.Equal(HttpStatusCode.OK, bResponse.StatusCode);
        Assert.Equal(2, (await StoredSettingsAsync(legacy, key)).PortfolioId);
    }

    [Fact]
    public async Task On_separate_storage_the_renewal_race_leaves_the_ticket_as_login_wrote_it()
    {
        Assert.SkipWhen(Storage != "Separate", "Only for Separate storage: on Ticket a change rewrites the ticket.");
        var clock = new TestClock();
        await using var legacy = CreateLegacy(clock);
        var key = legacy.SessionKeyOf(await legacy.SignInAsync(portfolio: 1));
        var atLogin = await StoredTicketBytesAsync(key);
        using var client = legacy.CreateHttpsClient();
        clock.Advance(TimeSpan.FromMinutes(16));

        var b = await StartHeldAsync(legacy, client, new HttpRequestMessage(HttpMethod.Get, "/companies"));
        Assert.Equal(HttpStatusCode.NoContent, (await ChangePortfolioAsync(client, 2)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ReleaseAsync(legacy, b)).StatusCode);

        var after = TicketSerializer.Default.Deserialize(await StoredTicketBytesAsync(key))!;
        var login = TicketSerializer.Default.Deserialize(atLogin)!;
        Assert.DoesNotContain(after.Principal.Claims, c => c.Type is TicketUserSettings.PortfolioClaim or TicketUserSettings.ModeClaim);
        Assert.Equal(login.Principal.Claims.Select(c => (c.Type, c.Value)), after.Principal.Claims.Select(c => (c.Type, c.Value)));
        // The renewal did write the ticket, with new times. Put the login's times back: then the bytes are the login's.
        Assert.True(after.Properties.ExpiresUtc > login.Properties.ExpiresUtc);
        after.Properties.IssuedUtc = login.Properties.IssuedUtc;
        after.Properties.ExpiresUtc = login.Properties.ExpiresUtc;
        Assert.Equal(atLogin, TicketSerializer.Default.Serialize(after));
    }
}
