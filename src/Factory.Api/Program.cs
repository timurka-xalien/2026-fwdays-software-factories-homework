using Factory.Api;
using Factory.Infrastructure.Persistence;
using Factory.Module.Execution;
using Factory.Module.Execution.Contracts;
using Factory.Module.Projects;
using Factory.Module.Verification;
using Factory.Module.Workflow;

if (args is ["preflight", ..])
{
    if (args is not ["preflight", "claude"])
    {
        Console.Error.WriteLine("Expected 'preflight claude' with no other arguments.");
        Environment.ExitCode = 2;
        return;
    }

    var builder = Host.CreateEmptyApplicationBuilder(null);
    builder.Services.AddExecution(null);
    using var diagnostic = builder.Build();
    var report = await diagnostic.Services.GetRequiredService<IClaudePreflight>().InspectAsync();
    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(report));
    Environment.ExitCode = report.Finding == ClaudeFinding.ProfileObserved ? 0 : 1;
    return;
}

if (args is ["run" or "follow" or "stop", ..])
{
    Environment.ExitCode = await AgentCli.RunAsync(args);
    return;
}

if (args is ["project", ..] or ["check", ..])
{
    Environment.ExitCode = await ProjectCli.RunAsync(args);
    return;
}

var app = FactoryHost.Build(args);

// After Build, where `dotnet ef` stops the program, so its commands never migrate the configured database.
var database = app.Configuration.GetConnectionString("Factory");
if (!string.IsNullOrWhiteSpace(database) && !await FactoryDatabase.PrepareAsync(database))
{
    Environment.ExitCode = 1;
    return;
}
await app.RunAsync();

namespace Factory.Api
{
    public static class FactoryHost
    {
        public static WebApplication Build(string[] args)
        {
            var builder = WebApplication.CreateBuilder(
                new WebApplicationOptions { Args = args, ContentRootPath = AppContext.BaseDirectory });
            builder.Services.AddHealthChecks();

            var connectionString = builder.Configuration.GetConnectionString("Factory");
            builder.Services.AddInfrastructure(connectionString);
            builder.Services.AddProjects(connectionString);
            builder.Services.AddExecution(connectionString, FactoryConfiguration.Agents(builder.Configuration));
            builder.Services.AddVerification(connectionString);
            builder.Services.AddWorkflow(connectionString);
            if (!string.IsNullOrWhiteSpace(connectionString))
            {
                builder.Services.AddHostedService<OutboxWorker>();
                if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux())
                {
                    builder.Services.AddHostedService<AgentRunWorker>();
                    builder.Services.AddHostedService<TaskWorker>();
                }
                var mock = builder.Configuration.GetValue<bool>("Factory:EnableMockExecution");
                var recover = (OperatingSystem.IsWindows() || OperatingSystem.IsLinux()) &&
                    builder.Configuration.GetValue<bool>("Factory:EnableCliRehearsalRecovery");
                var repairTask = builder.Configuration.GetValue<Guid?>("Factory:CliRepairTaskId");
                if (repairTask.HasValue)
                {
                    if (!recover || mock || repairTask == Guid.Empty)
                        throw new InvalidOperationException(
                            "CliRepairTaskId requires a task ID with CLI recovery enabled and mock execution disabled.");
                    ExecutionModule.RequireRehearsalWriter();
                }
                if (recover)
                {
                    builder.Services.AddHostedService(p =>
                        new CliRecoveryWorker(p.GetRequiredService<IServiceScopeFactory>(),
                            p.GetRequiredService<ILogger<CliRecoveryWorker>>(), repairTask));
                    builder.Services.AddHostedService<RecoveredCandidateWorker>();
                }
                if (mock)
                    builder.Services.AddHostedService<MockExecutionWorker>();
            }

            var app = builder.Build();
            app.MapHealthChecks("/health");
            if (!string.IsNullOrWhiteSpace(connectionString))
                TaskApi.Map(app, FactoryConfiguration.DataDirectory(builder.Configuration));
            return app;
        }
    }
}
