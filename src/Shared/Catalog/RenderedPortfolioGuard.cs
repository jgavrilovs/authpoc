using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using SessionPoc.Settings;

namespace SessionPoc.Catalog;

/// <summary>
/// The stale tab guard, for search actions only. A search carries the id of the portfolio its page was rendered with:
/// the SPA sends the header <see cref="Header"/>, the legacy search form sends the field <see cref="Field"/> (a GET
/// form, so it is in the query string). The guard compares it with the user's current portfolio. A request with no id
/// is not checked (a first page load, a bookmark). An id that is not a number is a mismatch.
///
/// The current portfolio comes from <see cref="IUserSettings.GetAsync"/>, which loads once per request. The search query
/// uses the same read (through the OwnPortfolio policy), so the id compared here is always the id that is queried.
///
/// One class for both apps. It tells them apart by the controller's [ApiController] attribute, which MVC exposes as
/// <see cref="IApiBehaviorMetadata"/> in the action's endpoint metadata:
/// - API (Portal.Api): reads the header; on a mismatch it answers 409 with the reason and the current portfolio, and the
///   action does not run. The OwnPortfolio policy has already run as the [Authorize] attribute, so the name is known.
/// - Legacy (Legacy.Mvc): reads the query field; on a mismatch it only records it for the request and lets the action
///   run. The action renders the current portfolio's page with a notice (read it with <see cref="PortfolioChanged"/>).
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class RenderedPortfolioGuard : Attribute, IAsyncActionFilter
{
    public const string Header = "X-Portfolio-Id";
    public const string Field = "portfolioId";
    public const string Reason = "portfolio_changed";

    /// <summary>True when the guard found a mismatch in this request (legacy only; the API has answered 409 instead).</summary>
    public static bool PortfolioChanged(HttpContext context) => context.Items.ContainsKey(typeof(RenderedPortfolioGuard));

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var http = context.HttpContext;
        var isApi = context.ActionDescriptor.EndpointMetadata.OfType<IApiBehaviorMetadata>().Any();
        var rendered = isApi ? http.Request.Headers[Header].ToString() : http.Request.Query[Field].ToString();

        // No settings: the OwnPortfolio policy fails, and that answer (403) is not the guard's business.
        if (rendered.Length > 0
            && await http.RequestServices.GetRequiredService<IUserSettings>().GetAsync() is { } settings
            && !(int.TryParse(rendered, out var id) && id == settings.PortfolioId))
        {
            if (isApi)
            {
                context.Result = new ConflictObjectResult(new { reason = Reason, portfolio = OwnPortfolio.Get(http) });
                return;
            }
            http.Items[typeof(RenderedPortfolioGuard)] = true;
        }

        await next();
    }
}
