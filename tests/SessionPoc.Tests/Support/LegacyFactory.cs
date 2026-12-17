using System.Net;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SessionPoc.Legacy.Controllers;
using SessionPoc.Session;

namespace SessionPoc.Tests.Support;

/// <summary>
/// Legacy.Mvc in memory, on the infra containers, with no Keycloak: both OIDC schemes talk to <see cref="Idp"/>
/// at https://idp.test (see <see cref="StartLoginAsync"/>). Adds POST /_test/signin, which signs in staff:anna
/// (portfolio 1 unless ?portfolio= says otherwise, mode Simple). Clients share one cookie jar, <see cref="Cookies"/>.
/// Pass apiAddress to point the /api proxy at a running Portal.Api, and webRoot to serve static files from another folder.
/// </summary>
public sealed class LegacyFactory(InfraFixture infra, TimeProvider? time = null, string? apiAddress = null, string? webRoot = null)
    : WebApplicationFactory<HomeController>
{
    public static readonly Uri Origin = new("https://localhost");
    public const string IdpOrigin = FakeIdp.Origin;

    public CookieContainer Cookies { get; } = new();

    public FakeIdp Idp { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureLogging(logging => logging.ClearProviders());
        builder.UseSetting("ConnectionStrings:Redis", infra.RedisConnectionString);
        builder.UseSetting("ConnectionStrings:Portal", infra.PostgresConnectionString);
        if (apiAddress is not null)
            builder.UseSetting("ReverseProxy:Clusters:api:Destinations:portal-api:Address", apiAddress);

        builder.ConfigureServices(services =>
        {
            if (time is not null)
                services.Replace(ServiceDescriptor.Singleton(time));
            services.AddTransient<IStartupFilter, TestSignIn>();
            // Static files and the SPA fallback both read StaticFileOptions from DI. (UseWebRoot is not enough: in
            // Development the static web assets manifest still serves the project's own wwwroot.)
            if (webRoot is not null)
                services.PostConfigure<StaticFileOptions>(options => options.FileProvider = new PhysicalFileProvider(webRoot));
            // Configure runs before the handler's PostConfigure, which then wraps this in a static configuration manager
            // and keeps this backchannel.
            services.ConfigureAll<OpenIdConnectOptions>(options =>
            {
                options.Configuration = Idp.CreateConfiguration();
                options.Backchannel = new HttpClient(Idp);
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

    public sealed record PendingLogin(string Scheme, string State, string Nonce);

    /// <summary>Starts a login as the browser would: GET /login/{scheme}, keeping the correlation and nonce cookies.</summary>
    public async Task<PendingLogin> StartLoginAsync(HttpClient client, string scheme)
    {
        var response = await client.GetAsync($"/login/{scheme}", TestContext.Current.CancellationToken);
        var query = QueryHelpers.ParseQuery(response.Headers.Location!.Query);
        return new PendingLogin(scheme, query["state"]!, query["nonce"]!);
    }

    /// <summary>Finishes a login as Keycloak's form_post would, with an id token for the given user.</summary>
    public Task<HttpResponseMessage> FinishLoginAsync(HttpClient client, PendingLogin login, string username, string name)
    {
        Idp.NextUser = (username, name, login.Nonce);
        var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["code"] = "fake-code", ["state"] = login.State });
        return client.PostAsync($"/signin-{login.Scheme}", form, TestContext.Current.CancellationToken);
    }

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
