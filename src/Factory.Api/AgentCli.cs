using System.Text.Json;
using System.Text.Json.Serialization;
using Factory.Infrastructure.Persistence;
using Factory.Module.Execution;
using Factory.Module.Execution.Contracts;
using Factory.Module.Projects;
using Factory.Module.Projects.Contracts;

namespace Factory.Api;

// The way to give an agent a task until the HTTP API exists. It starts no web server and no worker.
internal static class AgentCli
{
    private const string Usage = """
        run <projectId> <task.txt>
        follow <runId>
        stop <runId>
        """;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    // 0 the agent finished its task, 1 it did not, 2 the request was wrong, 3 the run was lost.
    public static async Task<int> RunAsync(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(FactoryConfiguration.HostSettings());
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        var connectionString = builder.Configuration.GetConnectionString("Factory");
        if (string.IsNullOrWhiteSpace(connectionString))
            return Refuse("Set ConnectionStrings__Factory to the factory's database.");
        if (!await FactoryDatabase.PrepareAsync(connectionString))
            return 2;
        builder.Services.AddInfrastructure(connectionString).AddProjects(connectionString)
            .AddExecution(connectionString, FactoryConfiguration.Agents(builder.Configuration));
        using var host = builder.Build();
        await using var scope = host.Services.CreateAsyncScope();
        var runs = scope.ServiceProvider.GetRequiredService<IAgentRuns>();
        try
        {
            if (args is ["run", var project, var task] && Guid.TryParse(project, out var projectId))
                return await StartAsync(scope.ServiceProvider.GetRequiredService<IProjectRegistry>(), runs,
                    projectId, await File.ReadAllTextAsync(task), FactoryConfiguration.DataDirectory(builder.Configuration));
            if (args is ["follow", var follow] && Guid.TryParse(follow, out var followId))
                return await FollowAsync(runs, followId);
            if (args is ["stop", var stop] && Guid.TryParse(stop, out var stopId))
            {
                if (!await runs.RequestStopAsync(stopId))
                    return Refuse("No run with this ID is preparing or running.");
                // Follow it here too, so it stops even when no other follower is left.
                await FollowAsync(runs, stopId);
                return 0;
            }
            return Refuse(Usage);
        }
        catch (Exception error) when (error is ArgumentException or KeyNotFoundException or IOException or
            UnauthorizedAccessException)
        {
            return Refuse(error.Message);
        }
    }

    private static async Task<int> StartAsync(IProjectRegistry projects, IAgentRuns runs, Guid projectId,
        string task, string data)
    {
        var project = await projects.GetCurrentAsync(projectId);
        if (project?.Settings.Source is not { } source)
            return Refuse("No active project with a repository has this ID.");
        var agent = project.Settings.Agent ?? new AgentSettings();

        var runId = Guid.CreateVersion7();
        // Printed first, so that another terminal can stop the run while it is still being prepared.
        Console.Error.WriteLine($"Run {runId}");
        if (runs.RestartWarning is { } warning)
            Console.Error.WriteLine(warning);
        await runs.StartAsync(new AgentRunRequest(runId, projectId, project.VersionId, agent.Name, agent.Model,
            project.Settings.Billing == BillingMode.Api ? AgentBilling.ApiKey : AgentBilling.Subscription,
            TimeSpan.FromMinutes(agent.TimeLimitMinutes), source.Repository, source.Base, source.Setup,
            TimeSpan.FromMinutes(source.CommandTimeoutMinutes), task, data));
        return await FollowAsync(runs, runId);
    }

    private static async Task<int> FollowAsync(IAgentRuns runs, Guid runId)
    {
        var report = await runs.FollowAsync(runId, line => Console.Error.WriteLine(line));
        Console.WriteLine(JsonSerializer.Serialize(report, Json));
        return report.State switch { AgentRunState.Finished => 0, AgentRunState.Lost => 3, _ => 1 };
    }

    private static int Refuse(string message)
    {
        Console.Error.WriteLine(message);
        return 2;
    }
}
