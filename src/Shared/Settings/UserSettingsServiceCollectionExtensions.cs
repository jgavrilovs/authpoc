using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace SessionPoc.Settings;

public static class UserSettingsServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IUserSettings"/>, scoped, as Settings:Storage says. Only "Ticket" exists so far; any other
    /// value stops the app at startup. Needs AddCatalog.
    /// </summary>
    public static IServiceCollection AddUserSettings(this IServiceCollection services, IConfiguration config)
    {
        var storage = config["Settings:Storage"];
        switch (storage)
        {
            case "Ticket":
                services.AddScoped<IUserSettings, TicketUserSettings>();
                break;
            default:
                throw new InvalidOperationException($"Settings:Storage is '{storage}'. Set it to 'Ticket'.");
        }
        services.AddHttpContextAccessor();
        return services;
    }
}
