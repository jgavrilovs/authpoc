using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.StackExchangeRedis;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StackExchange.Redis;

namespace SessionPoc.Session;

public static class SessionServiceCollectionExtensions
{
    /// <summary>
    /// Cookie auth shared by both apps: same cookie, same Data Protection key ring and ticket store in Redis.
    /// Redis, the lifetime and the stores are resolved when first used (not here), so tests can swap configuration.
    /// The cookie handler takes its clock from the TimeProvider in DI (AuthenticationBuilder post-configures
    /// AuthenticationSchemeOptions.TimeProvider), so replacing TimeProvider changes the handler and the store together.
    /// </summary>
    public static IServiceCollection AddPortalSession(this IServiceCollection services, IConfiguration config, bool readOnly)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IConnectionMultiplexer>(_ =>
            ConnectionMultiplexer.Connect(config.GetConnectionString("Redis")
                ?? throw new InvalidOperationException("ConnectionStrings:Redis is not set.")));
        // Portal.Api gets no writable store at all, so nothing there can inject one.
        if (!readOnly)
        {
            services.AddSingleton<RedisTicketStore>();
            services.AddSingleton<TokenStore>();
        }

        var dataProtection = services.AddDataProtection().SetApplicationName(SessionDefaults.ApplicationName);
        // Portal.Api must never create keys: with an empty ring it would cache a ring that lacks Legacy.Mvc's key.
        // With generation off, an empty ring throws instead of being cached, so the next call retries and a cookie
        // read (SecureDataFormat.Unprotect catches it) means "signed out".
        if (readOnly)
            dataProtection.DisableAutomaticKeyGeneration();
        // Same as PersistKeysToStackExchangeRedis, but takes Redis from the real container instead of building a second one.
        services.AddOptions<KeyManagementOptions>().Configure<IConnectionMultiplexer>((options, redis) =>
            options.XmlRepository = new RedisXmlRepository(() => redis.GetDatabase(), SessionDefaults.DataProtectionKey));

        services.AddAuthentication(SessionDefaults.Scheme).AddCookie(SessionDefaults.Scheme, options =>
        {
            options.Cookie.Name = SessionDefaults.CookieName;
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Lax;
            // The __Host- prefix needs Path=/ (the default would be the request's PathBase) and no Domain (none is set).
            options.Cookie.Path = "/";
            options.SlidingExpiration = !readOnly;
        });

        var cookieOptions = services.AddOptions<CookieAuthenticationOptions>(SessionDefaults.Scheme)
            .Configure(options => options.ExpireTimeSpan = config.GetValue("Session:Lifetime", TimeSpan.FromMinutes(30)));
        if (readOnly)
            cookieOptions.Configure<IConnectionMultiplexer, TimeProvider>((options, redis, time) =>
                options.SessionStore = new ReadOnlyTicketStore(new RedisTicketStore(redis, time)));
        else
            cookieOptions.Configure<RedisTicketStore>((options, store) => options.SessionStore = store);

        return services;
    }
}
