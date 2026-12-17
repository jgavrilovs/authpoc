using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using SessionPoc.Session;
using SessionPoc.Tests.Support;
using StackExchange.Redis;

namespace SessionPoc.Tests;

[Collection(InfraCollection.Name)]
public sealed class TicketStoreTests : IAsyncLifetime
{
    private readonly InfraFixture _infra;
    private IConnectionMultiplexer _redis = null!;
    private RedisTicketStore _store = null!;

    public TicketStoreTests(InfraFixture infra) => _infra = infra;

    public async ValueTask InitializeAsync()
    {
        _redis = await ConnectionMultiplexer.ConnectAsync(_infra.RedisConnectionString);
        _store = new RedisTicketStore(_redis, TimeProvider.System);
    }

    public async ValueTask DisposeAsync() => await _redis.DisposeAsync();

    private static AuthenticationTicket NewTicket(TimeSpan lifetime)
    {
        var identity = new ClaimsIdentity([new Claim("sub", "alice"), new Claim("portfolio", "1")], "test");
        var props = new AuthenticationProperties { ExpiresUtc = DateTimeOffset.UtcNow + lifetime };
        return new AuthenticationTicket(new ClaimsPrincipal(identity), props, CookieAuthenticationDefaults.AuthenticationScheme);
    }

    [Fact]
    public async Task Store_then_retrieve_returns_same_claims()
    {
        var key = await _store.StoreAsync(NewTicket(TimeSpan.FromMinutes(30)));

        var ticket = await _store.RetrieveAsync(key);

        Assert.NotNull(ticket);
        Assert.Equal("alice", ticket.Principal.FindFirstValue("sub"));
        Assert.Equal("1", ticket.Principal.FindFirstValue("portfolio"));
    }

    [Fact]
    public async Task Stored_ticket_knows_its_session_key()
    {
        var key = await _store.StoreAsync(NewTicket(TimeSpan.FromMinutes(30)));

        var ticket = await _store.RetrieveAsync(key);

        Assert.Equal(key, ticket!.Properties.Items[SessionDefaults.SessionKeyItem]);
    }

    [Fact]
    public async Task Store_sets_ttl_from_expires_utc()
    {
        var key = await _store.StoreAsync(NewTicket(TimeSpan.FromMinutes(30)));

        var ttl = await _redis.GetDatabase().KeyTimeToLiveAsync(SessionDefaults.TicketKeyPrefix + key);

        Assert.NotNull(ttl);
        Assert.InRange(ttl.Value, TimeSpan.FromMinutes(29), TimeSpan.FromMinutes(30));
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Fact]
    public async Task Ttl_is_measured_with_the_injected_clock()
    {
        var clock = new DateTimeOffset(2030, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var store = new RedisTicketStore(_redis, new FixedClock(clock));
        var ticket = NewTicket(TimeSpan.Zero);
        ticket.Properties.ExpiresUtc = clock.AddMinutes(10);

        var key = await store.StoreAsync(ticket);

        var ttl = await _redis.GetDatabase().KeyTimeToLiveAsync(SessionDefaults.TicketKeyPrefix + key);
        Assert.NotNull(ttl);
        Assert.InRange(ttl.Value, TimeSpan.FromMinutes(9), TimeSpan.FromMinutes(10));
    }

    [Fact]
    public async Task Store_rejects_ticket_without_expiry()
    {
        var ticket = NewTicket(TimeSpan.FromMinutes(30));
        ticket.Properties.ExpiresUtc = null;

        await Assert.ThrowsAsync<InvalidOperationException>(() => _store.StoreAsync(ticket));
    }

    [Fact]
    public async Task Renew_rejects_ticket_without_expiry()
    {
        var ticket = NewTicket(TimeSpan.FromMinutes(30));
        var key = await _store.StoreAsync(ticket);
        ticket.Properties.ExpiresUtc = null;

        await Assert.ThrowsAsync<InvalidOperationException>(() => _store.RenewAsync(key, ticket));
    }

    [Fact]
    public async Task Renew_of_an_expired_ticket_is_skipped()
    {
        var ticket = NewTicket(TimeSpan.FromMinutes(30));
        var key = await _store.StoreAsync(ticket);
        var expired = NewTicket(TimeSpan.FromMinutes(-1));
        expired.Principal.AddIdentity(new ClaimsIdentity([new Claim("changed", "yes")]));

        await _store.RenewAsync(key, expired);

        Assert.Null((await _store.RetrieveAsync(key))!.Principal.FindFirstValue("changed"));
    }

    [Fact]
    public async Task Renew_after_remove_does_not_recreate_session()
    {
        var ticket = NewTicket(TimeSpan.FromMinutes(30));
        var key = await _store.StoreAsync(ticket);
        await _store.RemoveAsync(key);

        await _store.RenewAsync(key, ticket);

        Assert.Null(await _store.RetrieveAsync(key));
    }

    [Fact]
    public async Task Read_only_store_does_not_remove_or_renew()
    {
        var ticket = NewTicket(TimeSpan.FromMinutes(30));
        var key = await _store.StoreAsync(ticket);
        var readOnly = new ReadOnlyTicketStore(_store);
        var renewed = NewTicket(TimeSpan.FromMinutes(30));
        renewed.Principal.AddIdentity(new ClaimsIdentity([new Claim("changed", "yes")]));

        await readOnly.RenewAsync(key, renewed);
        await readOnly.RemoveAsync(key);

        var after = await readOnly.RetrieveAsync(key);
        Assert.NotNull(after);
        Assert.Null(after.Principal.FindFirstValue("changed"));
    }

    [Fact]
    public async Task Read_only_store_rejects_store()
    {
        var readOnly = new ReadOnlyTicketStore(_store);

        await Assert.ThrowsAsync<InvalidOperationException>(() => readOnly.StoreAsync(NewTicket(TimeSpan.FromMinutes(30))));
    }
}
