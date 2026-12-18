using System.Security.Claims;
using Dapper;
using Microsoft.AspNetCore.Http;
using Npgsql;
using SessionPoc.Session;

namespace SessionPoc.Settings;

/// <summary>
/// Settings kept apart from the session, the Stage 3 fix. Postgres (table user_settings) is the truth; Redis holds a
/// versioned copy (<see cref="SettingsCache"/>). The ticket carries no settings and is never rewritten by a change.
/// Each change updates one column and raises the version in one statement, so two changes at once cannot undo each other.
/// </summary>
public sealed class SeparateUserSettings(IHttpContextAccessor accessor, NpgsqlDataSource db, SettingsCache cache) : IUserSettings
{
    private const string Columns = "portfolio_id as portfolioid, mode, version";

    private bool _loaded;
    private UserSettings? _settings;

    private string UserId => (accessor.HttpContext
        ?? throw new InvalidOperationException("SeparateUserSettings is used outside an HTTP request.")).User.GetCurrentUser().UserId;

    // Dapper matches the columns to this constructor by name, ignoring case.
    private sealed record Row(int PortfolioId, string Mode, int Version)
    {
        public UserSettings ToSettings() => new(PortfolioId, Enum.Parse<UserMode>(Mode), Version);
    }

    public async ValueTask<UserSettings?> GetAsync()
    {
        if (_loaded)
            return _settings;

        var userId = UserId;
        _settings = await cache.ReadAsync(userId);
        if (_settings is null)
        {
            await using var conn = await db.OpenConnectionAsync();
            _settings = (await conn.QuerySingleOrDefaultAsync<Row>(
                $"select {Columns} from user_settings where user_id = @userId", new { userId }))?.ToSettings();
            if (_settings is not null)
                await cache.WriteIfNewerAsync(userId, _settings);
        }
        _loaded = true;
        return _settings;
    }

    /// <summary>Only a portfolio of the user's own: the update matches no row otherwise.</summary>
    public Task<UserSettings?> SetPortfolioAsync(int portfolioId) => UpdateAsync(
        $"""
        update user_settings set portfolio_id = @portfolioId, version = version + 1
        where user_id = @userId
          and exists (select 1 from user_portfolios where user_id = @userId and portfolio_id = @portfolioId)
        returning {Columns}
        """, new { userId = UserId, portfolioId });

    public Task<UserSettings?> SetModeAsync(UserMode mode) => UpdateAsync(
        $"update user_settings set mode = @mode, version = version + 1 where user_id = @userId returning {Columns}",
        new { userId = UserId, mode = mode.ToString() });

    /// <summary>
    /// Creates the row on the user's first login. On a later login it keeps the row, unless the saved portfolio is no
    /// longer one of the user's own: then it moves to the first own portfolio and raises the version. One statement, so
    /// it cannot race a switch. The new row is offered to the cache, or Redis would keep serving the lost portfolio until
    /// its time to live ends. The ticket gets no settings claims.
    /// </summary>
    public async Task<IReadOnlyList<Claim>> CreateAtLoginAsync(string userId, int firstPortfolioId)
    {
        Row? changed;
        await using (var conn = await db.OpenConnectionAsync())
            changed = await conn.QuerySingleOrDefaultAsync<Row>(
                $"""
                insert into user_settings (user_id, portfolio_id, mode, version) values (@userId, @firstPortfolioId, 'Simple', 1)
                on conflict (user_id) do update
                    set portfolio_id = excluded.portfolio_id, version = user_settings.version + 1
                    where not exists (select 1 from user_portfolios p
                                      where p.user_id = excluded.user_id and p.portfolio_id = user_settings.portfolio_id)
                returning {Columns}
                """, new { userId, firstPortfolioId });
        if (changed is not null)
            await cache.WriteIfNewerAsync(userId, changed.ToSettings());
        return [];
    }

    /// <summary>Runs one UPDATE ... RETURNING, then offers the new row to the cache. Null when no row was updated.</summary>
    private async Task<UserSettings?> UpdateAsync(string sql, object parameters)
    {
        UserSettings? changed;
        await using (var conn = await db.OpenConnectionAsync())
            changed = (await conn.QuerySingleOrDefaultAsync<Row>(sql, parameters))?.ToSettings();
        if (changed is null)
            return null;

        await cache.WriteIfNewerAsync(UserId, changed);
        _settings = changed;
        _loaded = true;
        return changed;
    }
}
