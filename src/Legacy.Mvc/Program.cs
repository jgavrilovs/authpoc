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
