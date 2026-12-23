using Factory.Infrastructure.Messaging;
using Factory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Factory.MessagingTests;

internal sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("FACTORY_TEST_PORT") is null)
            Skip = "Run tests/Test-Migrations.ps1 -IncludeMessaging with disposable PostgreSQL.";
    }
}

public abstract class PostgresFixture : IAsyncLifetime
{
    // Each case clones the freshly migrated template inside the rehearsal's disposable cluster.
    private readonly string database = $"scenario_{Guid.NewGuid():N}";
    private string Connection(string name) => new NpgsqlConnectionStringBuilder
    {
        Host = "127.0.0.1",
        Port = int.Parse(Environment.GetEnvironmentVariable("FACTORY_TEST_PORT")!),
        Username = "factory_check",
        Database = name,
        Pooling = false
    }.ConnectionString;

    public async Task InitializeAsync()
    {
        await using var admin = new NpgsqlConnection(Connection("postgres"));
        await admin.OpenAsync();
        await using var create = new NpgsqlCommand($"CREATE DATABASE {database} TEMPLATE factory_check", admin);
        await create.ExecuteNonQueryAsync();

        await ExecuteAsync("""
            CREATE SCHEMA fixture;
            CREATE TABLE fixture.attempts ("Id" uuid PRIMARY KEY, "Completed" boolean NOT NULL);
            CREATE TABLE fixture.requests (attempt_id uuid PRIMARY KEY, sha text NOT NULL);
            CREATE TABLE fixture.deliveries (message_id uuid NOT NULL);
            """);
    }

    public Task DisposeAsync() => Task.CompletedTask; // The rehearsal removes the entire cluster.

    private protected TestDbContext OpenContext() =>
        new(new DbContextOptionsBuilder<TestDbContext>().UseNpgsql(Connection(database)).Options);

    protected async Task ExecuteAsync(string sql)
    {
        await using var db = OpenContext();
        await db.Database.ExecuteSqlRawAsync(sql);
    }

    protected async Task<long> CountAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(Connection(database));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    protected async Task DispatchAsync(Action<IServiceCollection>? register = null)
    {
        var services = new ServiceCollection();
        services.AddInfrastructure(Connection(database));
        services.AddFactoryDbContext<TestDbContext>(Connection(database), "fixture");
        if (register is null)
        {
            services.AddEventHandler<AttemptCompleted, TestDbContext, RequestVerification>("workflow.verify");
            services.AddEventHandler<AttemptCompleted, TestDbContext, RecordDelivery>("observer");
        }
        else
            register(services);

        // A fresh provider loses all process-local state between polls.
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IOutboxDispatcher>().DispatchPendingAsync(CancellationToken.None);
    }
}
