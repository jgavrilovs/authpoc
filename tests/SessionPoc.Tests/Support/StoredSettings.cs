using Dapper;
using Npgsql;
using SessionPoc.Settings;

namespace SessionPoc.Tests.Support;

/// <summary>Reads a user's settings row straight from Postgres (Separate storage), as the tests' source of truth.</summary>
public static class StoredSettings
{
    public const string Anna = "staff:anna";

    private sealed record Row(int PortfolioId, string Mode, int Version);

    public static async Task<UserSettings?> RowAsync(InfraFixture infra, string userId = Anna)
    {
        await using var db = NpgsqlDataSource.Create(infra.PostgresConnectionString);
        await using var conn = await db.OpenConnectionAsync(TestContext.Current.CancellationToken);
        var row = await conn.QuerySingleOrDefaultAsync<Row>(
            "select portfolio_id as portfolioid, mode, version from user_settings where user_id = @userId", new { userId });
        return row is null ? null : new UserSettings(row.PortfolioId, Enum.Parse<UserMode>(row.Mode), row.Version);
    }
}
