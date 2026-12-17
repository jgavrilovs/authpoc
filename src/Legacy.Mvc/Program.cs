using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using SessionPoc.Catalog;
using SessionPoc.Legacy.Auth;
using SessionPoc.Session;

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
        if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
            context.RedirectUri = context.Request.PathBase + context.Options.LoginPath;
        return redirectToLogin(context);
    };
    // There is no access-denied page: a forbidden result is a plain 403. (CompaniesController renders its own 403 page.)
    options.Events.OnRedirectToAccessDenied = context =>
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    };
});
builder.Services.AddAuthentication().AddOidcLogins(builder.Configuration);
builder.Services.AddAuthorization();
builder.Services.AddControllersWithViews(options => options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute()));
builder.Services.AddReverseProxy().LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"));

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
app.MapFallbackToFile("/app/{**path}", "app/index.html");

app.Run();
