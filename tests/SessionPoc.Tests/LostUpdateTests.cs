using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Authentication;
using SessionPoc.Session;
using SessionPoc.Settings;
using SessionPoc.Tests.Support;
using StackExchange.Redis;

namespace SessionPoc.Tests;

/// <summary>
/// Two requests of one session overlap: request B reads the ticket, then request A changes the portfolio, then B
/// finishes. The gate (<see cref="RequestGate"/>) forces this order. Each test asserts the correct result, read from the
/// ticket in Redis. The first two FAIL in this stage on purpose: they show the lost update that a later stage fixes.
/// </summary>
[Collection(InfraCollection.Name)]
[Trait("Category", "Race")]
public sealed class LostUpdateTests(InfraFixture infra) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IConnectionMultiplexer _redis = null!;

    public async ValueTask InitializeAsync() => _redis = await ConnectionMultiplexer.ConnectAsync(infra.RedisConnectionString);

    public async ValueTask DisposeAsync() => await _redis.DisposeAsync();

    private async Task<UserSettings> StoredSettingsAsync(string key) =>
        TicketUserSettings.FromClaims(TicketSerializer.Default.Deserialize(
            (byte[])(await _redis.GetDatabase().StringGetAsync(SessionDefaults.TicketKeyPrefix + key))!)!.Principal)!;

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
        await using var legacy = new LegacyFactory(infra, clock);
        var key = legacy.SessionKeyOf(await legacy.SignInAsync(portfolio: 1));
        using var client = legacy.CreateHttpsClient();
        clock.Advance(TimeSpan.FromMinutes(16));

        var b = await StartHeldAsync(legacy, client, new HttpRequestMessage(HttpMethod.Get, "/companies"));
        var a = await ChangePortfolioAsync(client, 2);
        Assert.Equal(HttpStatusCode.NoContent, a.StatusCode);
        Assert.Equal(2, (await StoredSettingsAsync(key)).PortfolioId);
        var bResponse = await ReleaseAsync(legacy, b);

        Assert.Equal(HttpStatusCode.OK, bResponse.StatusCode);
        var portfolio = (await StoredSettingsAsync(key)).PortfolioId;
        Assert.True(portfolio == 2,
            $"Lost update: Redis says portfolio {portfolio}, expected 2. Request B read the ticket before the change; " +
            $"its renewal wrote that old copy back and put portfolio {portfolio} back.");
    }

    [Fact]
    public async Task Portfolio_change_survives_a_mode_change_that_started_before_it()
    {
        await using var legacy = new LegacyFactory(infra);
        var key = legacy.SessionKeyOf(await legacy.SignInAsync(portfolio: 1));
        using var client = legacy.CreateHttpsClient();

        var b = await StartHeldAsync(legacy, client, new HttpRequestMessage(HttpMethod.Put, "/api/me/settings/mode")
        {
            Content = JsonContent.Create(new { mode = "Advanced" }),
        });
        var a = await ChangePortfolioAsync(client, 2);
        Assert.Equal(HttpStatusCode.NoContent, a.StatusCode);
        Assert.Equal(2, (await StoredSettingsAsync(key)).PortfolioId);
        var bResponse = await ReleaseAsync(legacy, b);

        Assert.Equal(HttpStatusCode.NoContent, bResponse.StatusCode);
        var settings = await StoredSettingsAsync(key);
        Assert.Equal(UserMode.Advanced, settings.Mode);
        Assert.True(settings.PortfolioId == 2,
            $"Lost update: Redis says portfolio {settings.PortfolioId}, expected 2. Request B read the ticket before the change; " +
            $"its mode change wrote the whole ticket from that old copy and put portfolio {settings.PortfolioId} back.");
    }

    [Fact]
    public async Task Without_a_renewal_the_portfolio_change_survives()
    {
        await using var legacy = new LegacyFactory(infra, new TestClock());
        var key = legacy.SessionKeyOf(await legacy.SignInAsync(portfolio: 1));
        using var client = legacy.CreateHttpsClient();

        var b = await StartHeldAsync(legacy, client, new HttpRequestMessage(HttpMethod.Get, "/companies"));
        var a = await ChangePortfolioAsync(client, 2);
        Assert.Equal(HttpStatusCode.NoContent, a.StatusCode);
        Assert.Equal(2, (await StoredSettingsAsync(key)).PortfolioId);
        var bResponse = await ReleaseAsync(legacy, b);

        Assert.Equal(HttpStatusCode.OK, bResponse.StatusCode);
        Assert.Equal(2, (await StoredSettingsAsync(key)).PortfolioId);
    }
}
