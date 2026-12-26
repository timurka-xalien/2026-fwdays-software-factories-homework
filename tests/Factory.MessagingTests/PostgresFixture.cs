using Factory.Infrastructure.Messaging;
using Factory.Infrastructure.Persistence;
using Factory.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Factory.MessagingTests;

public abstract class PostgresFixture : PostgresScenario
{
    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await ExecuteAsync("""
            CREATE SCHEMA fixture;
            CREATE TABLE fixture.attempts ("Id" uuid PRIMARY KEY, "Completed" boolean NOT NULL);
            CREATE TABLE fixture.requests (attempt_id uuid PRIMARY KEY, sha text NOT NULL);
            CREATE TABLE fixture.deliveries (message_id uuid NOT NULL);
            INSERT INTO infrastructure.outbox_routes (source_module, event_type, event_version, handler_id)
            VALUES ('Execution', 'AttemptCompleted', 1, 'workflow.verify'),
                   ('Execution', 'AttemptCompleted', 1, 'observer');
            """);
    }

    private protected TestDbContext OpenContext() =>
        new(new DbContextOptionsBuilder<TestDbContext>().UseNpgsql(ConnectionString).Options);

    protected async Task DispatchAsync(Action<IServiceCollection>? register = null)
    {
        var services = new ServiceCollection();
        services.AddInfrastructure(ConnectionString);
        services.AddFactoryDbContext<TestDbContext>(ConnectionString, "fixture");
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
