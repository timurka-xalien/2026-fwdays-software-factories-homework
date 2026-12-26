using Factory.Infrastructure.Persistence;
using Factory.Module.Execution;
using Factory.Module.Projects;
using Factory.Module.Verification;
using Factory.Module.Workflow;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Factory.ArchitectureTests;

public class MigrationOwnershipTests
{
    [Theory]
    [InlineData("infrastructure")]
    [InlineData("execution")]
    [InlineData("projects")]
    [InlineData("verification")]
    [InlineData("workflow")]
    public void Only_infrastructure_migrates_the_shared_tables(string schema)
    {
        var services = new ServiceCollection();
        services.AddInfrastructure(null).AddProjects(null).AddExecution(null).AddVerification(null).AddWorkflow(null);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var contextType = Assert.Single(services.Select(service => service.ServiceType),
            type => type.IsSubclassOf(typeof(DbContext)) &&
                type.Name.Equals($"{schema}DbContext", StringComparison.OrdinalIgnoreCase));
        var context = (DbContext)scope.ServiceProvider.GetRequiredService(contextType);

        var model = context.GetService<IDesignTimeModel>().Model;
        Assert.Equal(schema, model.GetDefaultSchema());
        Assert.False(context.Database.HasPendingModelChanges());

        var script = context.GetService<IMigrator>().GenerateScript();
        Assert.Contains($"CREATE TABLE IF NOT EXISTS {schema}.migration_history", script);

        foreach (var name in new[] { "outbox_routes", "outbox_deliveries" })
        {
            Assert.Equal(schema == "infrastructure",
                model.GetRelationalModel().FindTable(name, "infrastructure") != null);
            Assert.Equal(schema == "infrastructure", script.Contains($"CREATE TABLE infrastructure.{name} "));
        }

        foreach (var name in new[] { "inbox", "outbox", "event_log" })
        {
            var table = model.GetRelationalModel().FindTable(name, "infrastructure");
            Assert.True(table is not null, $"{contextType.Name} must map infrastructure.{name}.");
            Assert.Equal(schema != "infrastructure", table.IsExcludedFromMigrations);

            var create = $"CREATE TABLE infrastructure.{name} ";
            if (schema == "infrastructure")
                Assert.Contains(create, script);
            else
                Assert.DoesNotContain(create, script);
        }
    }
}
