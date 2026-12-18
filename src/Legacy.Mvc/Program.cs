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
app.UseRouting();
// Authentication runs for every routed request, the proxied /api/* included, so API calls also slide the session.
app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
// No authorization policy on the proxy route: Portal.Api answers 401 itself.
app.MapReverseProxy();
// Only paths that do not look like a file: a missing /app/assets/*.js is a 404, not index.html served as script.
app.MapFallbackToFile("/app/{**path:nonfile}", "app/index.html");

app.Run();
