using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using StackExchange.Redis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SessionPoc.Session;
using SessionPoc.Tests.Support;

namespace SessionPoc.Tests;

[Collection(InfraCollection.Name)]
public sealed class SessionWiringTests(InfraFixture infra)
{
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    // Redis database 1 is used only by the key-ring tests below, so their empty ring cannot disturb other tests.
    private ServiceProvider Build(bool readOnly, TimeProvider? time = null, string? redisSuffix = null)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Redis"] = infra.RedisConnectionString + redisSuffix })
            .Build();
        var services = new ServiceCollection().AddLogging();
        if (time is not null)
            services.AddSingleton(time);
        services.AddPortalSession(config, readOnly);
        return services.BuildServiceProvider();
    }

    [Theory]
    [InlineData(false, typeof(RedisTicketStore), true)]
    [InlineData(true, typeof(ReadOnlyTicketStore), false)]
    public void Cookie_options_match_the_shared_contract(bool readOnly, Type storeType, bool sliding)
    {
        using var sp = Build(readOnly);

        var options = sp.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(SessionDefaults.Scheme);

        Assert.IsType(storeType, options.SessionStore);
        Assert.Equal("__Host-portal.auth", options.Cookie.Name);
        Assert.Equal("/", options.Cookie.Path);
        Assert.Null(options.Cookie.Domain);
        Assert.Equal(CookieSecurePolicy.Always, options.Cookie.SecurePolicy);
        Assert.True(options.Cookie.HttpOnly);
        Assert.Equal(SameSiteMode.Lax, options.Cookie.SameSite);
        Assert.Equal(sliding, options.SlidingExpiration);
        Assert.Equal(TimeSpan.FromMinutes(30), options.ExpireTimeSpan);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Writable_ticket_store_is_injectable_only_in_the_writing_app(bool readOnly, bool injectable)
    {
        using var sp = Build(readOnly);

        Assert.Equal(injectable, sp.GetService<RedisTicketStore>() is not null);
    }

    [Fact]
    public void Cookie_handler_uses_the_time_provider_from_di()
    {
        var clock = new FixedClock(new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero));
        using var sp = Build(readOnly: false, clock);

        var options = sp.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(SessionDefaults.Scheme);

        Assert.Same(clock, options.TimeProvider);
    }

    private static AuthenticationTicket NewTicket()
    {
        var identity = new ClaimsIdentity([new Claim("sub", "alice")], "test");
        return new AuthenticationTicket(new ClaimsPrincipal(identity), new AuthenticationProperties(), SessionDefaults.Scheme);
    }

    private static ISecureDataFormat<AuthenticationTicket> Format(ServiceProvider sp) =>
        sp.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(SessionDefaults.Scheme).TicketDataFormat;

    private ServiceProvider BuildOnEmptyKeyRing(bool readOnly)
    {
        const string suffix = ",defaultDatabase=1";
        using (var redis = ConnectionMultiplexer.Connect(infra.RedisConnectionString + suffix))
            redis.GetDatabase().KeyDelete(SessionDefaults.DataProtectionKey);
        return Build(readOnly, redisSuffix: suffix);
    }

    [Fact]
    public void Read_only_app_reads_cookie_protected_by_the_other_app()
    {
        using var legacy = BuildOnEmptyKeyRing(readOnly: false);
        using var api = BuildOnEmptyKeyRing(readOnly: true);

        var cookie = Format(legacy).Protect(NewTicket());
        var ticket = Format(api).Unprotect(cookie);

        Assert.NotNull(ticket);
        Assert.Equal("alice", ticket.Principal.FindFirstValue("sub"));
    }

    [Fact]
    public async Task Read_only_app_started_first_recovers_and_creates_no_key()
    {
        using var api = BuildOnEmptyKeyRing(readOnly: true);
        using var legacy = Build(readOnly: false, redisSuffix: ",defaultDatabase=1");
        var keys = api.GetRequiredService<IConnectionMultiplexer>().GetDatabase();

        // Empty ring: the cookie read means "signed out", not an exception, and no key is created.
        // The cookie is well formed (protected with a ring in another Redis database) so the read reaches the key ring.
        using var stranger = Build(readOnly: false, redisSuffix: ",defaultDatabase=2");
        Assert.Null(Format(api).Unprotect(Format(stranger).Protect(NewTicket())));
        Assert.Equal(0, await keys.ListLengthAsync(SessionDefaults.DataProtectionKey));

        // The failure was not cached: once the other app has created a key, the read-only app can read.
        var cookie = Format(legacy).Protect(NewTicket());
        var ticket = Format(api).Unprotect(cookie);

        Assert.NotNull(ticket);
        Assert.Equal("alice", ticket.Principal.FindFirstValue("sub"));
    }

    [Fact]
    public void Session_info_without_session_key_says_so()
    {
        var properties = new AuthenticationProperties { IssuedUtc = DateTimeOffset.UtcNow, ExpiresUtc = DateTimeOffset.UtcNow };

        var error = Assert.Throws<InvalidOperationException>(() => SessionInfo.KeyOf(properties));

        Assert.Contains(SessionDefaults.SessionKeyItem, error.Message);
    }
}
