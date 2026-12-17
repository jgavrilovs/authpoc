using Testcontainers.PostgreSql;
using Testcontainers.Redis;

namespace SessionPoc.Tests.Support;

/// <summary>Throwaway Redis and Postgres containers (same image tags as compose.yaml), shared by a test collection.</summary>
public sealed class InfraFixture : IAsyncLifetime
{
    private readonly RedisContainer _redis = new RedisBuilder("redis:8").Build();

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:18")
        .WithDatabase("portal")
        .WithUsername("portal")
        .WithPassword("dev-only-password")
        .WithResourceMapping(new FileInfo(Path.Combine(RepoRoot(), "infra", "postgres", "init.sql")), new DirectoryInfo("/docker-entrypoint-initdb.d"))
        .Build();

    public string RedisConnectionString => _redis.GetConnectionString();

    public string PostgresConnectionString => _postgres.GetConnectionString();

    public async ValueTask InitializeAsync() =>
        await Task.WhenAll(_redis.StartAsync(), _postgres.StartAsync());

    public async ValueTask DisposeAsync()
    {
        await _redis.DisposeAsync();
        await _postgres.DisposeAsync();
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "SessionPoc.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("SessionPoc.slnx not found above the test binaries.");
    }
}

[CollectionDefinition(Name)]
public sealed class InfraCollection : ICollectionFixture<InfraFixture>
{
    public const string Name = "Infra";
}
