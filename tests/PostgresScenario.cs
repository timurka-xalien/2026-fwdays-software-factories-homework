using Npgsql;
using Xunit;

namespace Factory.Tests;

internal sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("FACTORY_TEST_PORT") is null)
            Skip = "Run tests/Test-Migrations.ps1 -IncludeTests with disposable PostgreSQL.";
    }
}

public abstract class PostgresScenario : IAsyncLifetime
{
    // Each case clones the freshly migrated template inside the rehearsal's disposable cluster.
    private readonly string database = $"scenario_{Guid.NewGuid():N}";
    protected string ConnectionString => Connection(database);

    private static string Connection(string name) => new NpgsqlConnectionStringBuilder
    {
        Host = "127.0.0.1",
        Port = int.Parse(Environment.GetEnvironmentVariable("FACTORY_TEST_PORT")!),
        Username = "factory_check",
        Database = name,
        Pooling = false
    }.ConnectionString;

    public virtual async Task InitializeAsync()
    {
        await using var admin = new NpgsqlConnection(Connection("postgres"));
        await admin.OpenAsync();
        await using var create = new NpgsqlCommand($"CREATE DATABASE {database} TEMPLATE factory_check", admin);
        await create.ExecuteNonQueryAsync();
    }

    public virtual Task DisposeAsync() => Task.CompletedTask; // The rehearsal removes the entire cluster.

    protected async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    protected async Task<long> CountAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }
}
