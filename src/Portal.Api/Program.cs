using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication.Cookies;
using SessionPoc.Catalog;
using SessionPoc.Session;
using SessionPoc.Settings;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddPortalSession(builder.Configuration, readOnly: true);
builder.Services.AddCatalog(builder.Configuration);
builder.Services.AddUserSettings(builder.Configuration);
// For endpoints carrying IDisableCookieRedirectMetadata, which [ApiController] adds, the cookie handler's default
// events answer 401 or 403 but still set a Location header to the login or access-denied page
// (CookieAuthenticationEvents, release/11.0). An API has no such pages, so answer with the bare status.
builder.Services.Configure<CookieAuthenticationOptions>(SessionDefaults.Scheme, options =>
{
    options.Events.OnRedirectToLogin = context => { context.Response.StatusCode = StatusCodes.Status401Unauthorized; return Task.CompletedTask; };
    options.Events.OnRedirectToAccessDenied = context => { context.Response.StatusCode = StatusCodes.Status403Forbidden; return Task.CompletedTask; };
});
builder.Services.AddAuthorization();
builder.Services.AddControllers()
    .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));

var app = builder.Build();

app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();

app.Run();
