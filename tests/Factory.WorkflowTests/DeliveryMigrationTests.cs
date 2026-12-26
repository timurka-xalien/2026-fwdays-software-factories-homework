using Factory.Infrastructure.Messaging;
using Factory.Infrastructure.Persistence;
using Factory.Module.Execution;
using Factory.Module.Projects;
using Factory.Module.Verification;
using Factory.Module.Verification.Contracts;
using Factory.Module.Workflow;
using Factory.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Factory.WorkflowTests;

public class DeliveryMigrationTests : PostgresScenario
{
    [PostgresFact]
    public async Task Migrated_routes_match_the_controllers_registered_handlers()
    {
        var services = new ServiceCollection().AddInfrastructure(ConnectionString).AddProjects(ConnectionString)
            .AddExecution(ConnectionString).AddVerification(ConnectionString).AddWorkflow(ConnectionString);
        // Inspect the same internal subscription descriptors that the dispatcher resolves.
        var registrations = services.Where(s => s.ServiceType.Name == "ISubscription").ToArray();
        Assert.NotEmpty(registrations);
        Assert.Equal(registrations.Length, await CountAsync("SELECT count(*) FROM infrastructure.outbox_routes"));
        var dbType = Assert.Single(services.Select(s => s.ServiceType), t => t.Name == "InfrastructureDbContext");
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var db = (DbContext)scope.ServiceProvider.GetRequiredService(dbType);
        foreach (var registration in registrations)
        {
            var type = registration.ServiceType;
            var instance = registration.ImplementationInstance;
            var contract = Assert.IsType<EventContract>(type.GetProperty("Contract")!.GetValue(instance));
            var id = Assert.IsType<string>(type.GetProperty("HandlerId")!.GetValue(instance));
            Assert.True(await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS (SELECT 1 FROM infrastructure.outbox_routes
                    WHERE source_module = {contract.SourceModule} AND event_type = {contract.EventType}
                      AND event_version = {contract.Version} AND handler_id = {id}) AS "Value"
                """).SingleAsync(), $"Missing database route for {contract} -> {id}");
        }
    }

    [PostgresFact]
    public async Task Upgrade_preserves_receipts_and_recovers_only_missing_handlers_even_after_acknowledgement()
    {
        var services = new ServiceCollection().AddInfrastructure(ConnectionString);
        var type = Assert.Single(services.Select(s => s.ServiceType), t => t.Name == "InfrastructureDbContext");
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var db = (DbContext)scope.ServiceProvider.GetRequiredService(type);
        await db.Database.MigrateAsync("ProtectEventLog");

        var context = new EventContext(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var result = new CandidateChecked(new string('a', 40), "requirements", "checker", Verdict.Passed);
        var partial = EventWriter.StageForPublication(db, result, context);
        var complete = EventWriter.StageForPublication(db, result, context);
        var pending = EventWriter.StageForPublication(db, result, context);
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE infrastructure.outbox SET dispatched_at = now() WHERE message_id = {partial};
            INSERT INTO infrastructure.inbox (message_id, handler_id, processed_at)
            VALUES ({partial}, 'workflow.candidate-checked', now()),
                   ({partial}, 'retired', now()),
                   ({complete}, 'workflow.candidate-checked', now()),
                   ({complete}, 'workflow.task-checked', now());
            """);

        await db.Database.MigrateAsync();
        Assert.Equal(6, await CountAsync("SELECT count(*) FROM infrastructure.outbox_deliveries"));
        Assert.Equal(3, await CountAsync("""
            SELECT count(*) FROM infrastructure.outbox_deliveries d
            JOIN infrastructure.inbox i USING (message_id, handler_id)
            WHERE d.delivered_at = i.processed_at
            """));
        Assert.Equal(3, await CountAsync("SELECT count(*) FROM infrastructure.event_log"));
        Assert.Equal(4, await CountAsync("SELECT count(*) FROM infrastructure.inbox"));
        var missing = await db.Database.SqlQuery<string>($"""
            SELECT handler_id AS "Value" FROM infrastructure.outbox_deliveries
            WHERE message_id = {partial} AND delivered_at IS NULL
            """).SingleAsync();
        Assert.Equal("workflow.task-checked", missing);
        Assert.Equal(2, await CountAsync($"""
            SELECT count(*) FROM infrastructure.outbox_deliveries
            WHERE message_id = '{pending}' AND delivered_at IS NULL
            """));
        Assert.Equal(1, await CountAsync($"""
            SELECT count(*) FROM infrastructure.outbox
            WHERE message_id = '{complete}' AND dispatched_at IS NOT NULL
            """));
    }
}
