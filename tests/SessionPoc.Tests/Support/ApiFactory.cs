using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using SessionPoc.Api.Controllers;

namespace SessionPoc.Tests.Support;

/// <summary>
/// Portal.Api in memory, on the infra containers. Anchored on MeController because both apps have a Program class.
/// Pass a TimeProvider to control the clock the cookie handler and the ticket store both use.
/// storage sets Settings:Storage. UseSetting values reach the app as command-line arguments, the last configuration
/// source of WebApplication.CreateBuilder, so they beat an environment variable such as Settings__Storage.
/// </summary>
public sealed class ApiFactory(InfraFixture infra, TimeProvider? time = null, string storage = "Separate")
    : WebApplicationFactory<MeController>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureLogging(logging => logging.ClearProviders());
        builder.UseSetting("ConnectionStrings:Redis", infra.RedisConnectionString);
        builder.UseSetting("ConnectionStrings:Portal", infra.PostgresConnectionString);
        builder.UseSetting("Settings:Storage", storage);
        if (time is not null)
            builder.ConfigureServices(services => services.Replace(ServiceDescriptor.Singleton(time)));
    }

    /// <summary>The auth cookie is Secure, so the client must talk https for it to be sent back.</summary>
    public HttpClient CreateHttpsClient() =>
        CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
}
