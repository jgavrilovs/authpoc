using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using SessionPoc.Session;

namespace SessionPoc.Catalog;

/// <summary>
/// The one check that the portfolio in the user's claims is still one of the user's own. Used as the authorization
/// policy <see cref="PolicyName"/> by every endpoint that shows portfolio data, in both apps. Signed out: challenge.
/// Signed in with a portfolio that is not (or no longer) the user's: forbid. On success the portfolio is kept
/// for the request; read it with <see cref="Get"/>.
/// </summary>
public sealed class OwnPortfolio : IAuthorizationRequirement
{
    public const string PolicyName = "OwnPortfolio";

    public static Portfolio Get(HttpContext context) =>
        context.Items[typeof(OwnPortfolio)] as Portfolio
        ?? throw new InvalidOperationException($"The endpoint has no [Authorize(Policy = OwnPortfolio.PolicyName)].");

    private sealed class Handler(CompanyCatalog catalog) : AuthorizationHandler<OwnPortfolio>
    {
        protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, OwnPortfolio requirement)
        {
            // Endpoint routing passes the HttpContext as the resource.
            if (context.Resource is not HttpContext http || context.User.Identity?.IsAuthenticated != true)
                return;

            var user = context.User.GetCurrentUser();
            var portfolio = (await catalog.GetPortfoliosAsync(user.UserId)).FirstOrDefault(p => p.Id == user.PortfolioId);
            if (portfolio is null)
                return;

            http.Items[typeof(OwnPortfolio)] = portfolio;
            context.Succeed(requirement);
        }
    }

    public static IServiceCollection AddPolicy(IServiceCollection services)
    {
        services.AddSingleton<IAuthorizationHandler, Handler>();
        services.AddAuthorizationBuilder().AddPolicy(PolicyName, policy => policy
            .RequireAuthenticatedUser()
            .AddRequirements(new OwnPortfolio()));
        return services;
    }
}
