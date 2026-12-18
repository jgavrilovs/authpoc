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

    /// <summary>The tokens of the last token response.</summary>
    public (string AccessToken, string RefreshToken, string IdToken)? LastIssued { get; private set; }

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

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri!.AbsolutePath != "/token" || NextUser is not { } user)
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));

        var accessToken = "fake-access-" + Guid.NewGuid();
        var refreshToken = "fake-refresh-" + Guid.NewGuid();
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
        var body = JsonSerializer.Serialize(new
        {
            access_token = accessToken, token_type = "Bearer", expires_in = ExpiresIn, refresh_token = refreshToken, id_token = idToken,
        });
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        });
    }
}
