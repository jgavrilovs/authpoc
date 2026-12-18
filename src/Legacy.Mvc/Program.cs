using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;
using SessionPoc.Catalog;
using SessionPoc.Legacy.Auth;
using SessionPoc.Session;
using SessionPoc.Settings;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddPortalSession(builder.Configuration, readOnly: false);
builder.Services.AddCatalog(builder.Configuration);
builder.Services.Configure<CookieAuthenticationOptions>(SessionDefaults.Scheme, options =>
{
    // A signed-out page request goes to the sign-in choice, which passes returnUrl on to /login/{idp}.
    options.LoginPath = "/";
    options.ReturnUrlParameter = "returnUrl";

    // Only a GET or HEAD can be returned to: after login the browser would GET a POST-only path such as
    // /suggestions and get 405. Other methods go to the sign-in choice with no returnUrl.
    var redirectToLogin = options.Events.OnRedirectToLogin;
    options.Events.OnRedirectToLogin = context =>
    {
        // [ApiController] endpoints carry IDisableCookieRedirectMetadata, for which the default handler answers 401 but
        // still sets a Location header (as in Portal.Api). The SPA's JSON calls get the bare status.
        if (context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<IDisableCookieRedirectMetadata>() is not null)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        }
        if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
            context.RedirectUri = context.Request.PathBase + context.Options.LoginPath;
        return redirectToLogin(context);
    };
    // The session key exists only now: the login's tokens are written under it.
    options.Events.OnSignedIn = OidcLogins.StoreTokensAsync;
    // There is no access-denied page: a forbidden result is a plain 403. (CompaniesController renders its own 403 page.)
    options.Events.OnRedirectToAccessDenied = context =>
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    };
});
builder.Services.AddAuthentication().AddOidcLogins(builder.Configuration);
builder.Services.AddAuthorization();
builder.Services.AddUserSettings(builder.Configuration);
builder.Services.AddControllersWithViews(options => options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute()));
builder.Services.AddSingleton<TokenRefresher>();
builder.Services.AddReverseProxy().LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"));
// The SPA's index.html names its hashed assets, so a browser must check for a new one after every rebuild.
// Read by UseStaticFiles and by the SPA fallback below (both take StaticFileOptions from DI), and the fallback
// rewrites the path to /app/index.html before the file is served (StaticFilesEndpointRouteBuilderExtensions, release/11.0).
builder.Services.Configure<StaticFileOptions>(options => options.OnPrepareResponse = context =>
{
    if (context.Context.Request.Path == "/app/index.html")
        context.Context.Response.Headers.CacheControl = "no-cache";
});

var app = builder.Build();

// Static files first, so /app/assets/* is served before routing could match the SPA fallback below.
// UseStaticFiles reads wwwroot at run time, so a fresh SPA build needs no restart.
app.UseStaticFiles();
// The CSRF check for every /api/* path: Legacy.Mvc's own endpoints, the proxied ones and unknown paths alike. It runs
// before routing, authentication and the proxy, so a request without the header changes nothing and is never forwarded.
// (.NET 11's automatic CSRF check covers only endpoints with antiforgery metadata, and the proxy route has none.)
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api") && !context.Request.Headers.ContainsKey(SessionDefaults.CsrfHeader))
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsJsonAsync(new { reason = "csrf_header_required" });
        return;
    }
    await next();
});
app.UseRouting();
// Authentication runs for every routed request, the proxied /api/* included, so API calls also slide the session.
app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
// No authorization policy on the proxy route: Portal.Api answers 401 itself.
// The custom pipeline replaces YARP's default one, so the default steps are added back after the token step.
app.MapReverseProxy(proxy =>
{
    proxy.Use(EnsureFreshTokenAsync);
    proxy.UseSessionAffinity();
    proxy.UseLoadBalancing();
    proxy.UsePassiveHealthChecks();
});
// Only paths that do not look like a file: a missing /app/assets/*.js is a 404, not index.html served as script.
app.MapFallbackToFile("/app/{**path:nonfile}", "app/index.html");

app.Run();

// Before a signed-in request is proxied: refresh the access token if it is about to expire (one refresh per session at
// a time, see TokenRefresher), then send it as Authorization: Bearer. Portal.Api ignores it; a real downstream API
// would use it. A signed-out request, or a session without tokens, is proxied untouched.
static async Task EnsureFreshTokenAsync(HttpContext context, Func<Task> next)
{
    var auth = await context.AuthenticateAsync(SessionDefaults.Scheme);
    if (!auth.Succeeded)
    {
        await next();
        return;
    }

    var refresher = context.RequestServices.GetRequiredService<TokenRefresher>();
    var result = await refresher.EnsureFreshAsync(
        SessionInfo.KeyOf(auth.Properties!), auth.Principal!.GetCurrentUser().Idp, context.RequestAborted);
    switch (result.Outcome)
    {
        case TokenRefresher.Outcome.InvalidGrant:
            // The IdP has ended the login: end the session too (the ticket and the tokens leave Redis; the response
            // deletes the cookie, and this request no longer renews the session).
            await context.SignOutAsync(SessionDefaults.Scheme);
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        case TokenRefresher.Outcome.Failed:
            // The session is kept: the next request tries again.
            context.Response.StatusCode = StatusCodes.Status502BadGateway;
            return;
    }
    if (result.Tokens is { } tokens)
        context.Request.Headers.Authorization = "Bearer " + tokens.AccessToken;
    await next();
}
