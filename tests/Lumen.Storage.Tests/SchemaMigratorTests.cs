using Lumen.Domain;
using Microsoft.Data.Sqlite;

namespace Lumen.Storage.Tests;

public sealed class SchemaMigratorTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "lumen-storage-tests", Guid.NewGuid().ToString("N"));

    private static CancellationToken Ct => CancellationToken.None;

    public SchemaMigratorTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_directory, recursive: true);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task ADatabaseFromAnyEarlierVersionEndsWithTodaysSchemaAndItsCache(int version)
    {
        string old = await CreateAsync($"v{version}", [.. SchemaMigrator.Migrations.Take(version)]);

        Assert.Equal(await UpgradedSchemaAsync(Path.Combine(_directory, "fresh.db"), cached: null), await UpgradedSchemaAsync(old, cached: "kept"));
    }

    /// <summary>A branch once shipped today's fourth migration as its third, so its databases never had visits.</summary>
    [Fact]
    public async Task ADatabaseWhoseThirdMigrationWasTheTriageOneEndsWithTodaysSchema()
    {
        const string triageAsThird = """
            CREATE TABLE TriageResults (
                Repository TEXT NOT NULL, PullRequest INTEGER NOT NULL, HeadSha TEXT NOT NULL, Version TEXT NOT NULL,
                Result TEXT NOT NULL, At TEXT NOT NULL, PRIMARY KEY (Repository, PullRequest, HeadSha, Version));
            """;
        string old = await CreateAsync("branch", [.. SchemaMigrator.Migrations.Take(2), triageAsThird]);

        Assert.Equal(await UpgradedSchemaAsync(Path.Combine(_directory, "fresh.db"), cached: null), await UpgradedSchemaAsync(old, cached: "kept"));
    }

    private async Task<string> CreateAsync(string name, IReadOnlyList<string> migrations)
    {
        string path = Path.Combine(_directory, name + ".db");
        await using SqliteConnection connection = new($"Data Source={path}");
        await connection.OpenAsync(Ct);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = string.Join('\n', migrations)
            + "\nCREATE TABLE SchemaVersion (Version INTEGER NOT NULL);"
            + string.Concat(migrations.Select((_, i) => $"INSERT INTO SchemaVersion VALUES ({i + 1});"))
            + "INSERT INTO CacheEntries VALUES ('k', 'kept', '2026-10-01');";
        await command.ExecuteNonQueryAsync(Ct);
        return path;
    }

    private static async Task<List<string>> UpgradedSchemaAsync(string path, string? cached)
    {
        await using (SqliteReviewStore store = new(path, TimeProvider.System))
        {
            Assert.Equal(cached, await store.GetCacheAsync("k", Ct));
            Assert.Null(await store.GetVisitAsync(new PullRequestTarget(new PullRequestKey(new RepositoryRef("acme", "shop"), 1)), Ct));
        }

        await using SqliteConnection connection = new($"Data Source={path}");
        await connection.OpenAsync(Ct);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT m.name || '.' || c.name || ' ' || c.type || ' ' || c.pk FROM sqlite_master m, pragma_table_info(m.name) c WHERE m.type = 'table' ORDER BY 1;";
        await using SqliteDataReader reader = await command.ExecuteReaderAsync(Ct);
        List<string> columns = [];
        while (await reader.ReadAsync(Ct))
        {
            columns.Add(reader.GetString(0));
        }

        return columns;
    }
}
