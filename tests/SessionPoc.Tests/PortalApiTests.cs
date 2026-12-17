using System.Net;
using SessionPoc.Tests.Support;

namespace SessionPoc.Tests;

// Signed-in cases are in SharedSessionTests, where Legacy.Mvc issues a real cookie.
[Collection(InfraCollection.Name)]
public sealed class PortalApiTests(InfraFixture infra)
{
    [Theory]
    [InlineData("/api/me")]
    [InlineData("/api/companies")]
    public async Task Without_cookie_is_401_with_no_redirect(string url)
    {
        await using var factory = new ApiFactory(infra);
        using var client = factory.CreateHttpsClient();

        var response = await client.GetAsync(url, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }
}
