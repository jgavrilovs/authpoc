using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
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

    private ServiceProvider Build(bool readOnly, TimeProvider? time = null)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Redis"] = infra.RedisConnectionString })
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
        Assert.Equal("portal.auth", options.Cookie.Name);
        Assert.Equal(CookieSecurePolicy.Always, options.Cookie.SecurePolicy);
        Assert.True(options.Cookie.HttpOnly);
        Assert.Equal(SameSiteMode.Lax, options.Cookie.SameSite);
        Assert.Equal(sliding, options.SlidingExpiration);
        Assert.Equal(TimeSpan.FromMinutes(30), options.ExpireTimeSpan);
    }

    [Fact]
    public void Cookie_handler_uses_the_time_provider_from_di()
    {
        var clock = new FixedClock(new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero));
        using var sp = Build(readOnly: false, clock);

        var options = sp.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(SessionDefaults.Scheme);

        Assert.Same(clock, options.TimeProvider);
    }
}
