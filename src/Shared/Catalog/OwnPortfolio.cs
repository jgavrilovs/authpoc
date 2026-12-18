using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using SessionPoc.Session;
using SessionPoc.Settings;

namespace SessionPoc.Catalog;

/// <summary>
/// The one check that the user's current portfolio (from <see cref="IUserSettings"/>) is still one of the user's own, as
/// the authorization policy <see cref="PolicyName"/>. Every endpoint that shows portfolio data runs it: Portal.Api with
/// [Authorize(Policy = OwnPortfolio.PolicyName)], Legacy.Mvc by calling IAuthorizationService.AuthorizeAsync with the
/// HttpContext as the resource, so it can render its own 403 page. The policy fails when the user is signed out (the
/// attribute then challenges), has no settings, or the portfolio is not (or no longer) the user's (the attribute then
/// forbids). On success the portfolio and the user's list of portfolios, which the handler loads anyway, are kept for the
/// request; read them with <see cref="Get"/> and <see cref="GetAll"/>.
/// </summary>
public sealed class OwnPortfolio : IAuthorizationRequirement
{
    public const string PolicyName = "OwnPortfolio";

    public static Portfolio Get(HttpContext context) =>
        context.Items[typeof(OwnPortfolio)] as Portfolio
        ?? throw new InvalidOperationException(
            $"The {PolicyName} policy has not succeeded for this request. Apply it with [Authorize(Policy = OwnPortfolio.PolicyName)] " +
            "or run it with IAuthorizationService.AuthorizeAsync, passing the HttpContext as the resource.");

    public static IReadOnlyList<Portfolio> GetAll(HttpContext context) =>
        context.Items[typeof(IReadOnlyList<Portfolio>)] as IReadOnlyList<Portfolio>
        ?? throw new InvalidOperationException($"The {PolicyName} policy has not succeeded for this request.");

    private sealed class Handler(CompanyCatalog catalog, IUserSettings userSettings) : AuthorizationHandler<OwnPortfolio>
    {
        protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, OwnPortfolio requirement)
        {
            // The resource is the HttpContext: endpoint routing passes it for the attribute, Legacy.Mvc passes it itself.
            if (context.Resource is not HttpContext http || context.User.Identity?.IsAuthenticated != true)
                return;

            if (await userSettings.GetAsync() is not { } settings)
                return;

            var portfolios = await catalog.GetPortfoliosAsync(context.User.GetCurrentUser().UserId);
            var portfolio = portfolios.FirstOrDefault(p => p.Id == settings.PortfolioId);
            if (portfolio is null)
                return;

            http.Items[typeof(IReadOnlyList<Portfolio>)] = portfolios;
            http.Items[typeof(OwnPortfolio)] = portfolio;
            context.Succeed(requirement);
        }
    }

    public static IServiceCollection AddPolicy(IServiceCollection services)
    {
        // Scoped, for IUserSettings. The authorization service and handler provider are transient, resolved per request.
        services.AddScoped<IAuthorizationHandler, Handler>();
        services.AddAuthorizationBuilder().AddPolicy(PolicyName, policy => policy
            .RequireAuthenticatedUser()
            .AddRequirements(new OwnPortfolio()));
        return services;
    }
}
