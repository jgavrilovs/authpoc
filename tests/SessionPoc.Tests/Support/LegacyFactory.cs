using System.Net;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using SessionPoc.Legacy.Controllers;
using SessionPoc.Session;

namespace SessionPoc.Tests.Support;

/// <summary>
/// Legacy.Mvc in memory, on the infra containers, with no Keycloak: both OIDC schemes get a fixed configuration
/// pointing at https://idp.test, which is never contacted. Adds POST /_test/signin, which signs in staff:anna
/// (portfolio 1 unless ?portfolio= says otherwise, mode Simple). Clients share one cookie jar, <see cref="Cookies"/>.
/// Pass apiAddress to point the /api proxy at a running Portal.Api.
/// </summary>
public sealed class LegacyFactory(InfraFixture infra, TimeProvider? time = null, string? apiAddress = null)
    : WebApplicationFactory<HomeController>
{
    public static readonly Uri Origin = new("https://localhost");
    public const string IdpOrigin = "https://idp.test";

    public CookieContainer Cookies { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:Redis", infra.RedisConnectionString);
        builder.UseSetting("ConnectionStrings:Portal", infra.PostgresConnectionString);
        if (apiAddress is not null)
            builder.UseSetting("ReverseProxy:Clusters:api:Destinations:portal-api:Address", apiAddress);

        builder.ConfigureServices(services =>
        {
            if (time is not null)
                services.Replace(ServiceDescriptor.Singleton(time));
            services.AddTransient<IStartupFilter, TestSignIn>();
            // Configure runs before the handler's PostConfigure, which then wraps this in a static configuration manager.
            services.ConfigureAll<OpenIdConnectOptions>(options => options.Configuration = new OpenIdConnectConfiguration
            {
                AuthorizationEndpoint = IdpOrigin + "/auth",
                EndSessionEndpoint = IdpOrigin + "/logout",
            });
        });
    }

    /// <summary>No redirects are followed; cookies go to <see cref="Cookies"/>. https, because the auth cookie is Secure.</summary>
    public HttpClient CreateHttpsClient() => CreateDefaultClient(Origin, new CookieContainerHandler(Cookies));

    /// <summary>Signs in through the test endpoint and returns the auth cookie's value.</summary>
    public async Task<string> SignInAsync(int portfolio = 1)
    {
        using var client = CreateHttpsClient();
        var response = await client.PostAsync($"/_test/signin?portfolio={portfolio}", null, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        return AuthCookie ?? throw new InvalidOperationException("Sign-in set no auth cookie.");
    }

    public string? AuthCookie => Cookies.GetCookies(Origin)[SessionDefaults.CookieName]?.Value;

    /// <summary>The cookie as this app reads it: a ticket whose only claim is the session key.</summary>
    public AuthenticationTicket? Unprotect(string cookie) =>
        Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(SessionDefaults.Scheme)
            .TicketDataFormat.Unprotect(cookie);

    public string SessionKeyOf(string cookie) => Unprotect(cookie)!.Principal.Claims.Single().Value;

    private sealed class TestSignIn : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            // Not app.Map: it would move the path into PathBase, and the cookie would get Path=/_test/signin.
            app.Use(async (context, nextMiddleware) =>
            {
                if (context.Request.Path != "/_test/signin" || !HttpMethods.IsPost(context.Request.Method))
                {
                    await nextMiddleware(context);
                    return;
                }
                var portfolio = int.TryParse(context.Request.Query["portfolio"], out var id) ? id : 1;
                var anna = new CurrentUser("staff:anna", "Anna Berg", "staff", portfolio, UserMode.Simple);
                await context.SignInAsync(SessionDefaults.Scheme, anna.ToPrincipal());
            });
            next(app);
        };
    }
}
