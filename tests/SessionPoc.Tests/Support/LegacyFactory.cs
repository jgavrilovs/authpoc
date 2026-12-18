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
using SessionPoc.Settings;

namespace SessionPoc.Tests.Support;

/// <summary>
/// Legacy.Mvc in memory, on the infra containers, with no Keycloak: both OIDC schemes talk to <see cref="Idp"/>
/// at https://idp.test (see <see cref="StartLoginAsync"/>). Adds POST /_test/signin, which signs in staff:anna
/// (portfolio 1 unless ?portfolio= says otherwise, mode Simple). Clients share one cookie jar, <see cref="Cookies"/>.
/// Pass apiAddress to point the /api proxy at a running Portal.Api, and webRoot to serve static files from another folder.
/// storage sets Settings:Storage (see <see cref="ApiFactory"/> for why it beats an environment variable).
/// A request with the <see cref="RequestGate.Header"/> header is held by <see cref="Gate"/> once it has read its ticket.
/// </summary>
public sealed class LegacyFactory(
    InfraFixture infra, TimeProvider? time = null, string? apiAddress = null, string? webRoot = null, string storage = "Ticket")
    : WebApplicationFactory<HomeController>
{
    public static readonly Uri Origin = new("https://localhost");
    public const string IdpOrigin = FakeIdp.Origin;

    public CookieContainer Cookies { get; } = new();

    public FakeIdp Idp { get; } = new();

    /// <summary>Holds the one request that carries the <see cref="RequestGate.Header"/> header. One use per factory.</summary>
    public RequestGate Gate { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureLogging(logging => logging.ClearProviders());
        builder.UseSetting("ConnectionStrings:Redis", infra.RedisConnectionString);
        builder.UseSetting("ConnectionStrings:Portal", infra.PostgresConnectionString);
        builder.UseSetting("Settings:Storage", storage);
        if (apiAddress is not null)
            builder.UseSetting("ReverseProxy:Clusters:api:Destinations:portal-api:Address", apiAddress);

        builder.ConfigureServices(services =>
        {
            if (time is not null)
                services.Replace(ServiceDescriptor.Singleton(time));
            services.AddTransient<IStartupFilter, TestSignIn>();
            services.AddTransient<IStartupFilter>(_ => new GateFilter(Gate));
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
                var anna = new CurrentUser("staff:anna", "Anna Berg", "staff");
                var settingsClaims = await context.RequestServices.GetRequiredService<IUserSettings>()
                    .CreateAtLoginAsync(anna.UserId, portfolio);
                await context.SignInAsync(SessionDefaults.Scheme, anna.ToPrincipal(settingsClaims));
            });
            next(app);
        };
    }

    /// <summary>Puts the gate in front of the app's own pipeline, so it runs before UseAuthentication.</summary>
    private sealed class GateFilter(RequestGate gate) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, nextMiddleware) =>
            {
                if (context.Request.Headers.ContainsKey(RequestGate.Header))
                    await gate.HoldAsync(context);
                await nextMiddleware(context);
            });
            next(app);
        };
    }
}

/// <summary>
/// Test-only. Holds one request right after it has read its ticket from Redis, until the test releases it, so the test
/// can run another request in between. The order comes from these two signals, not from timing.
///
/// Why reading early is enough (CookieAuthenticationHandler and AuthenticationHandler, release/11.0):
/// - IAuthenticationHandlerProvider is scoped and keeps one handler per scheme for the request, so UseAuthentication,
///   [Authorize] and SignInAsync later get this same handler instance.
/// - AuthenticationHandler.AuthenticateAsync runs HandleAuthenticateAsync only once (HandleAuthenticateOnceAsync caches
///   _authenticateTask), and CookieAuthenticationHandler.EnsureCookieTicket reads the cookie and calls
///   SessionStore.RetrieveAsync only once (_readCookieTask). So the request keeps the ticket it read here.
/// - HandleAuthenticateAsync calls CheckForRefreshAsync, which decides about renewal here, with the clock as it is now,
///   and keeps a clone of this ticket (_refreshTicket). FinishResponseAsync, registered with Response.OnStarting in
///   InitializeHandlerAsync, writes that clone with SessionStore.RenewAsync, unless the request called SignInAsync
///   or SignOutAsync (_signInCalled, _signOutCalled).
/// </summary>
public sealed class RequestGate
{
    public const string Header = "X-Test-Gate";

    /// <summary>A broken test fails after this long instead of hanging.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly TaskCompletionSource _ticketRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes when the held request has read its ticket (and decided about renewal).</summary>
    public Task WaitUntilTicketReadAsync() => _ticketRead.Task.WaitAsync(Timeout, TestContext.Current.CancellationToken);

    /// <summary>Lets the held request continue.</summary>
    public void Release() => _released.TrySetResult();

    internal async Task HoldAsync(HttpContext context)
    {
        await context.AuthenticateAsync(SessionDefaults.Scheme);
        _ticketRead.TrySetResult();
        await _released.Task.WaitAsync(Timeout, context.RequestAborted);
    }
}
