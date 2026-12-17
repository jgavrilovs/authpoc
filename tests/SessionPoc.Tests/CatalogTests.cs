using Npgsql;
using SessionPoc.Catalog;
using SessionPoc.Tests.Support;

namespace SessionPoc.Tests;

[Collection(InfraCollection.Name)]
public sealed class CatalogTests(InfraFixture infra) : IAsyncLifetime
{
    private NpgsqlDataSource _db = null!;
    private CompanyCatalog Catalog => new(_db);

    public ValueTask InitializeAsync()
    {
        _db = NpgsqlDataSource.Create(infra.PostgresConnectionString);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await _db.DisposeAsync();

    [Fact]
    public async Task Search_returns_only_the_given_portfolio()
    {
        Assert.Equal(["Volvo"], (await Catalog.SearchAsync(2, "vo")).Select(c => c.Name));
        Assert.Empty(await Catalog.SearchAsync(1, "vo"));
    }

    [Fact]
    public async Task Search_is_case_insensitive()
    {
        Assert.Equal(["IKEA"], (await Catalog.SearchAsync(1, "ikea")).Select(c => c.Name));
        Assert.Equal(["IKEA"], (await Catalog.SearchAsync(1, "IKEA")).Select(c => c.Name));
    }

    [Fact]
    public async Task Empty_search_returns_whole_portfolio()
    {
        Assert.Equal(6, (await Catalog.SearchAsync(1, "")).Count);
        Assert.Equal(6, (await Catalog.SearchAsync(1, null)).Count);
    }

    [Theory]
    [InlineData("%")]
    [InlineData("_")]
    public async Task Wildcards_are_literal(string query) =>
        Assert.Empty(await Catalog.SearchAsync(1, query));

    [Fact]
    public async Task Portfolios_are_the_users_own()
    {
        Assert.Equal(["Retail", "Automotive"], (await Catalog.GetPortfoliosAsync("staff:anna")).Select(p => p.Name));
        Assert.Empty(await Catalog.GetPortfoliosAsync("staff:nobody"));
    }

    [Fact]
    public async Task Suggestion_is_saved()
    {
        var body = $"Add Saab ({Guid.NewGuid()})";

        await Catalog.AddSuggestionAsync("staff:anna", body);

        await using var cmd = _db.CreateCommand("select count(*) from suggestions where user_id = 'staff:anna' and body = @body");
        cmd.Parameters.AddWithValue("body", body);
        Assert.Equal(1L, (long)(await cmd.ExecuteScalarAsync(TestContext.Current.CancellationToken))!);
    }
}
