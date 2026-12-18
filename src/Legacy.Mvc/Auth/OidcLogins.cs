using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using SessionPoc.Catalog;
using SessionPoc.Session;
using SessionPoc.Settings;

namespace SessionPoc.Legacy.Auth;

/// <summary>
/// The two Keycloak logins. Each scheme is named after its realm and configured from Oidc:{scheme}
/// (Authority, ClientId, ClientSecret). The ticket gets the portal's own claims (see CurrentUser) and no tokens
/// (SaveTokens stays false): the tokens go to TokenStore in Redis, under the session's key.
/// </summary>
public static class OidcLogins
{
    public static readonly IReadOnlyList<string> Schemes = ["staff", "customers"];

    /// <summary>HttpContext.Items keys: the login's tokens until the session key exists, and the id token for logout.</summary>
    private static readonly object TokensItem = new();
    private static readonly object IdTokenHintItem = new();

    public static AuthenticationBuilder AddOidcLogins(this AuthenticationBuilder auth, IConfiguration config)
    {
        foreach (var scheme in Schemes)
        {
            auth.AddOpenIdConnect(scheme, options =>
            {
                var section = config.GetSection($"Oidc:{scheme}");
                options.Authority = section["Authority"];
                options.ClientId = section["ClientId"];
                options.ClientSecret = section["ClientSecret"];
                options.RequireHttpsMetadata = false; // Keycloak runs on http://localhost:8080 in this lab.

                options.ResponseType = OpenIdConnectResponseType.Code;
                options.UsePkce = true;
                options.SaveTokens = false;
                options.SignInScheme = SessionDefaults.Scheme;
                // Keep the id token's claim names (preferred_username, name) instead of mapping them to WS-* URIs.
                options.MapInboundClaims = false;

                // Paths registered in the realm's client; one set per scheme so the two handlers never share one.
                options.CallbackPath = $"/signin-{scheme}";
                options.SignedOutCallbackPath = $"/signout-callback-{scheme}";
                // No remote (front-channel) sign-out: the handler would end the session on any GET to that path,
                // because the ticket holds no sid or iss to check. Empty turns it off; the default is /signout-oidc.
                options.RemoteSignOutPath = PathString.Empty;

                options.Events.OnTokenValidated = async context =>
                {
                    await ReplaceWithPortalUserAsync(context);
                    if (context.Result is null) // not stopped by HandleResponse
                        KeepTokensForSignIn(context);
                };
                options.Events.OnTicketReceived = EndLiveSessionAsync;
                options.Events.OnRemoteFailure = context =>
                {
                    context.Response.Redirect("/?error=signin");
                    context.HandleResponse();
                    return Task.CompletedTask;
                };
                // The handler looks for the id token in the ticket (SaveTokens), where it never is. So the id token read
                // before the Cookies sign-out (SetIdTokenHint) is sent as id_token_hint: Keycloak then knows the client
                // and the session and logs out without asking (LogoutEndpoint, Keycloak 26). A session without tokens
                // (the tests' sign-in) sends client_id instead, which Keycloak needs to accept post_logout_redirect_uri.
                options.Events.OnRedirectToIdentityProviderForSignOut = context =>
                {
                    if (context.HttpContext.Items[IdTokenHintItem] is string idToken)
                        context.ProtocolMessage.IdTokenHint = idToken;
                    else
                        context.ProtocolMessage.ClientId = context.Options.ClientId;
                    return Task.CompletedTask;
                };
            });
        }
        return auth;
    }

    /// <summary>
    /// Replaces Keycloak's principal with the portal user. The settings storage starts the user on the first portfolio
    /// by id, mode Simple, and says which claims the ticket carries for that.
    /// </summary>
    private static async Task ReplaceWithPortalUserAsync(TokenValidatedContext context)
    {
        var idToken = context.Principal!;
        var username = idToken.FindFirstValue("preferred_username")
            ?? throw new InvalidOperationException("The id token has no preferred_username claim.");
        var userId = $"{context.Scheme.Name}:{username}";

        var catalog = context.HttpContext.RequestServices.GetRequiredService<CompanyCatalog>();
        var portfolio = (await catalog.GetPortfoliosAsync(userId)).FirstOrDefault();
        if (portfolio is null)
        {
            // Not signed in: HandleResponse stops the handler before the cookie is written.
            context.Response.Redirect("/?error=noportfolio");
            context.HandleResponse();
            return;
        }

        var user = new CurrentUser(userId, idToken.FindFirstValue("name") ?? username, context.Scheme.Name);
        var settingsClaims = await context.HttpContext.RequestServices.GetRequiredService<IUserSettings>()
            .CreateAtLoginAsync(userId, portfolio.Id);
        context.Principal = user.ToPrincipal(settingsClaims);
    }

    /// <summary>
    /// The token response is here, but the session key is not: the cookie handler creates it when it signs in.
    /// So the tokens wait in the request's Items for StoreTokensAsync. AccessExpiresAt is by the injected clock.
    /// </summary>
    private static void KeepTokensForSignIn(TokenValidatedContext context)
    {
        var response = context.TokenEndpointResponse
            ?? throw new InvalidOperationException("The login has no token response (only the code flow is used).");
        var now = context.HttpContext.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();
        context.HttpContext.Items[TokensItem] = new SessionTokens(
            response.AccessToken,
            response.RefreshToken,
            response.IdToken,
            now.AddSeconds(int.Parse(response.ExpiresIn, CultureInfo.InvariantCulture)));
    }

    /// <summary>
    /// The cookie handler's OnSignedIn: the ticket is stored, and its properties carry the session key. Writes the
    /// login's tokens under that key with the ticket's TTL. A sign-in without a login (no tokens kept) writes nothing.
    /// </summary>
    public static Task StoreTokensAsync(CookieSignedInContext context)
    {
        if (context.HttpContext.Items[TokensItem] is not SessionTokens tokens)
            return Task.CompletedTask;
        var services = context.HttpContext.RequestServices;
        var ttl = context.Properties!.ExpiresUtc!.Value - services.GetRequiredService<TimeProvider>().GetUtcNow();
        return services.GetRequiredService<TokenStore>().CreateAsync(SessionInfo.KeyOf(context.Properties), tokens, ttl);
    }

    /// <summary>Call before signing out of Cookies: that removes the tokens from Redis.</summary>
    public static async Task SetIdTokenHintAsync(HttpContext context)
    {
        var auth = await context.AuthenticateAsync(SessionDefaults.Scheme);
        if (!auth.Succeeded)
            return;
        var tokens = await context.RequestServices.GetRequiredService<TokenStore>().ReadAsync(SessionInfo.KeyOf(auth.Properties!));
        context.Items[IdTokenHintItem] = tokens?.IdToken;
    }

    /// <summary>
    /// Runs once the login has fully succeeded, just before the sign-in (RemoteAuthenticationHandler, release/11.0),
    /// so a login that fails at any step keeps the session that is already live.
    /// Another tab may have finished a login since this one started. Signing in now would renew that live session's
    /// key with this user's ticket, so end it first: sign-out removes the old key from Redis and clears the handler's
    /// key, so the sign-in that follows stores a new one. The response then carries the deleting Set-Cookie before the
    /// new one, and the browser keeps the last (CookieAuthenticationHandler, release/11.0).
    /// </summary>
    private static async Task EndLiveSessionAsync(TicketReceivedContext context)
    {
        if ((await context.HttpContext.AuthenticateAsync(SessionDefaults.Scheme)).Succeeded)
            await context.HttpContext.SignOutAsync(SessionDefaults.Scheme);
    }
}
