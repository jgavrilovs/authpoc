using SessionPoc.Settings;
using SessionPoc.Tests.Support;
using StackExchange.Redis;

namespace SessionPoc.Tests;

/// <summary>The versioned settings cache against real Redis. Each test uses its own user id, so tests do not meet.</summary>
[Collection(InfraCollection.Name)]
public sealed class SettingsCacheTests(InfraFixture infra) : IAsyncLifetime
{
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(10);

    private IConnectionMultiplexer _redis = null!;
    private SettingsCache _cache = null!;
    private readonly string _userId = $"test:{Guid.NewGuid()}";

    public async ValueTask InitializeAsync()
    {
        _redis = await ConnectionMultiplexer.ConnectAsync(infra.RedisConnectionString);
        _cache = new SettingsCache(_redis, Ttl);
    }

    public async ValueTask DisposeAsync() => await _redis.DisposeAsync();

    [Fact]
    public async Task Writes_when_absent()
    {
        var settings = new UserSettings(2, UserMode.Advanced, 1);

        Assert.True(await _cache.WriteIfNewerAsync(_userId, settings));

        Assert.Equal(settings, await _cache.ReadAsync(_userId));
    }

    [Fact]
    public async Task Greater_version_replaces()
    {
        await _cache.WriteIfNewerAsync(_userId, new UserSettings(1, UserMode.Simple, 1));
        var newer = new UserSettings(2, UserMode.Advanced, 2);

        Assert.True(await _cache.WriteIfNewerAsync(_userId, newer));

        Assert.Equal(newer, await _cache.ReadAsync(_userId));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(1)]
    public async Task Equal_or_lower_version_changes_nothing(int version)
    {
        var current = new UserSettings(2, UserMode.Advanced, 2);
        await _cache.WriteIfNewerAsync(_userId, current);

        Assert.False(await _cache.WriteIfNewerAsync(_userId, new UserSettings(1, UserMode.Simple, version)));

        Assert.Equal(current, await _cache.ReadAsync(_userId));
    }

    [Fact]
    public async Task Write_sets_a_time_to_live()
    {
        await _cache.WriteIfNewerAsync(_userId, new UserSettings(1, UserMode.Simple, 1));

        var ttl = await _redis.GetDatabase().KeyTimeToLiveAsync(SettingsCache.KeyOf(_userId));

        Assert.NotNull(ttl);
        Assert.InRange(ttl.Value, Ttl - TimeSpan.FromMinutes(1), Ttl);
    }

    [Fact]
    public async Task Read_of_a_missing_key_is_null()
    {
        Assert.Null(await _cache.ReadAsync(_userId));
    }
}
