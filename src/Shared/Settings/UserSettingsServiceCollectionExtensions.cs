using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace SessionPoc.Settings;

public static class UserSettingsServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IUserSettings"/>, scoped, as Settings:Storage says: "Ticket" (the Stage 2 way, with the lost
    /// update) or "Separate" (the fix). Any other value stops the app at startup. Needs AddCatalog, and for "Separate"
    /// also AddPortalSession (for Redis). Settings:CacheTtl sets the cache's time to live (default 10 minutes).
    /// </summary>
    public static IServiceCollection AddUserSettings(this IServiceCollection services, IConfiguration config)
    {
        var storage = config["Settings:Storage"];
        switch (storage)
        {
            case "Ticket":
                services.AddScoped<IUserSettings, TicketUserSettings>();
                break;
            case "Separate":
                services.AddSingleton(sp => new SettingsCache(sp.GetRequiredService<IConnectionMultiplexer>(),
                    config.GetValue("Settings:CacheTtl", TimeSpan.FromMinutes(10))));
                services.AddScoped<IUserSettings, SeparateUserSettings>();
                break;
            default:
                throw new InvalidOperationException($"Settings:Storage is '{storage}'. Set it to 'Ticket' or 'Separate'.");
        }
        services.AddHttpContextAccessor();
        return services;
    }
}
