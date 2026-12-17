using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication.Cookies;
using SessionPoc.Catalog;
using SessionPoc.Session;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddPortalSession(builder.Configuration, readOnly: true);
builder.Services.AddCatalog(builder.Configuration);
// The cookie handler's default for an API call is 401 *plus* a Location header to the login page.
// An API has no login page, so answer with the bare status.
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
