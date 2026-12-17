using System.Net;
using SessionPoc.Tests.Support;

namespace SessionPoc.Tests;

/// <summary>
/// How Legacy.Mvc serves the built SPA under /app/. The real build (wwwroot/app) is git-ignored, so these tests use
/// a temporary web root holding a stand-in index.html and one asset.
/// </summary>
[Collection(InfraCollection.Name)]
public sealed class SpaHostingTests(InfraFixture infra) : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly DirectoryInfo _webRoot = Directory.CreateTempSubdirectory("sessionpoc-wwwroot-");

    private LegacyFactory NewLegacy()
    {
        var app = _webRoot.CreateSubdirectory("app");
        File.WriteAllText(Path.Combine(app.FullName, "index.html"), "<!doctype html><title>SPA index</title>");
        File.WriteAllText(Path.Combine(app.CreateSubdirectory("assets").FullName, "index-abc123.js"), "console.log('spa');");
        return new LegacyFactory(infra, webRoot: _webRoot.FullName);
    }

    public void Dispose() => _webRoot.Delete(recursive: true);

    [Theory]
    [InlineData("/app")]
    [InlineData("/app/")]
    [InlineData("/app/companies")]
    [InlineData("/app/index.html")]
    public async Task Index_is_served_and_never_cached_without_revalidation(string path)
    {
        await using var legacy = NewLegacy();
        using var client = legacy.CreateHttpsClient();

        var response = await client.GetAsync(path, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("SPA index", await response.Content.ReadAsStringAsync(Ct));
        Assert.True(response.Headers.CacheControl?.NoCache, $"Cache-Control was '{response.Headers.CacheControl}'.");
    }

    [Fact]
    public async Task Existing_asset_is_served_as_is()
    {
        await using var legacy = NewLegacy();
        using var client = legacy.CreateHttpsClient();

        var response = await client.GetAsync("/app/assets/index-abc123.js", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("console.log('spa');", await response.Content.ReadAsStringAsync(Ct));
        Assert.NotEqual(true, response.Headers.CacheControl?.NoCache);
    }

    [Fact]
    public async Task Missing_asset_is_404_not_the_index()
    {
        await using var legacy = NewLegacy();
        using var client = legacy.CreateHttpsClient();

        // What a browser holding an index.html from before a rebuild asks for.
        var response = await client.GetAsync("/app/assets/index-old999.js", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
