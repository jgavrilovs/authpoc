using Dapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace SessionPoc.Catalog;

public sealed record Portfolio(int Id, string Name);

public sealed record Company(int Id, string Name, string Sector, string Country);

/// <summary>
/// Reads and writes the lab's Postgres data. Every query selects single-word column names that match the record
/// properties, so Dapper needs no snake_case mapping (portfolio_id and user_id appear only in WHERE and INSERT).
/// </summary>
public sealed class CompanyCatalog(NpgsqlDataSource db)
{
    public async Task<IReadOnlyList<Portfolio>> GetPortfoliosAsync(string userId)
    {
        await using var conn = await db.OpenConnectionAsync();
        return (await conn.QueryAsync<Portfolio>(
            """
            select p.id, p.name
            from portfolios p join user_portfolios up on up.portfolio_id = p.id
            where up.user_id = @userId
            order by p.id
            """, new { userId })).AsList();
    }

    /// <summary>Case-insensitive "contains" on the name. strpos instead of LIKE so % and _ are plain characters.</summary>
    public async Task<IReadOnlyList<Company>> SearchAsync(int portfolioId, string? query)
    {
        await using var conn = await db.OpenConnectionAsync();
        return (await conn.QueryAsync<Company>(
            """
            select id, name, sector, country
            from companies
            where portfolio_id = @portfolioId and strpos(lower(name), lower(@query)) > 0
            order by id
            """, new { portfolioId, query = query ?? "" })).AsList();
    }

    public async Task AddSuggestionAsync(string userId, string body)
    {
        await using var conn = await db.OpenConnectionAsync();
        await conn.ExecuteAsync("insert into suggestions (user_id, body) values (@userId, @body)", new { userId, body });
    }
}

public static class CatalogServiceCollectionExtensions
{
    /// <summary>
    /// Registers the catalog and the <see cref="OwnPortfolio"/> policy. The connection string is read when first used,
    /// so tests can swap configuration.
    /// </summary>
    public static IServiceCollection AddCatalog(this IServiceCollection services, IConfiguration config)
    {
        services.AddSingleton(_ => NpgsqlDataSource.Create(config.GetConnectionString("Portal")
            ?? throw new InvalidOperationException("ConnectionStrings:Portal is not set.")));
        services.AddSingleton<CompanyCatalog>();
        OwnPortfolio.AddPolicy(services);
        return services;
    }
}
