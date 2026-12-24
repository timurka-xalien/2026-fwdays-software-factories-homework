using Factory.Infrastructure.Persistence;
using Factory.Module.Execution.Contracts;
using Factory.Module.Execution.Features;
using Factory.Module.Execution.Features.StartAttempt;
using Factory.Module.Execution.Features.Cli;
using Factory.Module.Execution.Persistence;
using Microsoft.Extensions.DependencyInjection;

namespace Factory.Module.Execution;

public static class ExecutionModule
{
    public static void RequireRehearsalWriter()
    {
        if (!File.Exists(ClaudeAdapter.Image))
            throw new InvalidOperationException("The offline repair requires the test host's Claude stand-in.");
    }

    public static IServiceCollection AddExecution(this IServiceCollection services, string? connectionString)
        => services.AddFactoryDbContext<ExecutionDbContext>(connectionString, ExecutionDbContext.Schema)
            .AddSingleton<IImplementationWorkspace, ImplementationWorkspace>()
            .AddSingleton<IAgentRunner, MockAgentRunner>()
            .AddSingleton<IMockBillingProbe, MockBillingProbe>()
            .AddSingleton<IClaudePreflight, ClaudePreflight>()
            .AddScoped<CliRehearsal>()
            .AddScoped<ICliRehearsal>(p => p.GetRequiredService<CliRehearsal>())
            .AddScoped<IAttemptRegistry, StartAttemptHandler>()
            .AddScoped<IMockAttemptProcessor, MockAttemptProcessor>();
}
