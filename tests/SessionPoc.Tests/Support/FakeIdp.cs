using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace SessionPoc.Tests.Support;

/// <summary>
/// Stands in for Keycloak in tests: an OIDC configuration at https://idp.test with its own signing key, and a token
/// endpoint (the OIDC handler's backchannel) that answers with an id token for <see cref="NextUser"/>, an access token and
/// a refresh token. Every response has new token values, so a test can look for exactly those (see <see cref="LastIssued"/>).
/// The browser side is never contacted: tests read state and nonce from the authorize redirect and post the callback.
/// The refresh grant works like Keycloak with one-time refresh tokens: each refresh token is accepted once and replaced
/// by a new one; a used or unknown one gets invalid_grant. A refresh response has no id token.
/// </summary>
public sealed class FakeIdp : HttpMessageHandler
{
    public const string Origin = "https://idp.test";
    public const string ClientId = "portal";

    private readonly RsaSecurityKey _key = new(RSA.Create(2048)) { KeyId = "fake-idp" };

    /// <summary>Who the next token response is for, and the nonce from that login's authorize redirect.</summary>
    public (string Username, string Name, string Nonce)? NextUser { get; set; }

    /// <summary>Sends an at_hash that does not match the access token: the id token is accepted, then the token response fails.</summary>
    public bool SendWrongAtHash { get; set; }

    /// <summary>Lifetime of the access token, sent as expires_in.</summary>
    public const int ExpiresIn = 300;

    /// <summary>The tokens of the last token response. After a refresh, IdToken is still the login's.</summary>
    public (string AccessToken, string RefreshToken, string IdToken)? LastIssued { get; private set; }

    /// <summary>Answers every refresh with invalid_grant, as Keycloak does for a refresh token it no longer accepts.</summary>
    public bool RejectRefresh { get; set; }

    /// <summary>How many refresh requests came in, accepted or not.</summary>
    public int RefreshCount => _refreshCount;

    private int _refreshCount;

    // Every refresh token issued, and whether it was used. TryUpdate makes "use once" atomic for parallel requests.
    private readonly ConcurrentDictionary<string, bool> _refreshTokens = new();

    public OpenIdConnectConfiguration CreateConfiguration()
    {
        var configuration = new OpenIdConnectConfiguration
        {
            Issuer = Origin,
            AuthorizationEndpoint = Origin + "/auth",
            TokenEndpoint = Origin + "/token",
            EndSessionEndpoint = Origin + "/logout",
        };
        configuration.SigningKeys.Add(_key);
        return configuration;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri!.AbsolutePath != "/token")
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(cancellationToken));
        if (form["grant_type"] == "refresh_token")
            return Refresh(form);
        if (NextUser is not { } user)
            return new HttpResponseMessage(HttpStatusCode.NotFound);

        var accessToken = "fake-access-" + Guid.NewGuid();
        var refreshToken = NewRefreshToken();
        var idToken = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Origin,
            Audience = ClientId,
            Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new SigningCredentials(_key, SecurityAlgorithms.RsaSha256),
            Claims = new Dictionary<string, object>
            {
                ["sub"] = Guid.NewGuid().ToString(),
                ["preferred_username"] = user.Username,
                ["name"] = user.Name,
                ["nonce"] = user.Nonce,
                // at_hash: left half of SHA-256 of the access token, base64url (OIDC Core 3.1.3.6).
                ["at_hash"] = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(SendWrongAtHash ? "other" : accessToken))[..16]),
            },
        });
        LastIssued = (accessToken, refreshToken, idToken);
        return Json(HttpStatusCode.OK, new
        {
            access_token = accessToken, token_type = "Bearer", expires_in = ExpiresIn, refresh_token = refreshToken, id_token = idToken,
        });
    }

    private HttpResponseMessage Refresh(Dictionary<string, Microsoft.Extensions.Primitives.StringValues> form)
    {
        Interlocked.Increment(ref _refreshCount);
        var used = form["refresh_token"].ToString();
        if (form["client_id"] != ClientId || RejectRefresh || !_refreshTokens.TryUpdate(used, true, false))
            return Json(HttpStatusCode.BadRequest, new { error = "invalid_grant" });

        var accessToken = "fake-access-" + Guid.NewGuid();
        var refreshToken = NewRefreshToken();
        LastIssued = (accessToken, refreshToken, LastIssued!.Value.IdToken);
        return Json(HttpStatusCode.OK, new
        {
            access_token = accessToken, token_type = "Bearer", expires_in = ExpiresIn, refresh_token = refreshToken,
        });
    }

    private string NewRefreshToken()
    {
        var token = "fake-refresh-" + Guid.NewGuid();
        _refreshTokens[token] = false;
        return token;
    }

    private static HttpResponseMessage Json(HttpStatusCode status, object body) => new(status)
    {
        Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
    };
}
