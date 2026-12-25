using System.Data.Common;
using Factory.Infrastructure.Persistence;
using Factory.Module.Execution;
using Factory.Module.Projects;
using Factory.Module.Verification;
using Factory.Module.Workflow;
using Microsoft.EntityFrameworkCore;

namespace Factory.Api;

// Creates the database if it is missing and applies pending migrations, before the controller does anything else.
internal static class FactoryDatabase
{
    // False when the database could not be prepared. The reason is already on standard error.
    public static async Task<bool> PrepareAsync(string connectionString)
    {
        // Every module, whatever the command goes on to register for itself.
        var services = new ServiceCollection()
            .AddInfrastructure(connectionString).AddProjects(connectionString).AddExecution(connectionString)
            .AddVerification(connectionString).AddWorkflow(connectionString);
        var contexts = services.Select(service => service.ServiceType)
            .Where(type => type.IsSubclassOf(typeof(DbContext))).Distinct().ToArray();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        try
        {
            var applied = 0;
            foreach (var context in contexts)
            {
                var database = ((DbContext)scope.ServiceProvider.GetRequiredService(context)).Database;
                var pending = (await database.GetPendingMigrationsAsync()).Count();
                if (pending == 0)
                    continue;
                await database.MigrateAsync();
                applied += pending;
            }
            // Standard output belongs to the commands' reports.
            if (applied > 0)
                Console.Error.WriteLine($"Applied {applied} database migrations.");
            return true;
        }
        catch (DbException error)
        {
            Console.Error.WriteLine($"Cannot prepare the factory's database. {error.Message}");
            return false;
        }
    }
}
