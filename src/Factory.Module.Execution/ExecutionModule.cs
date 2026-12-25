using Factory.Infrastructure.Persistence;
using Factory.Module.Execution.Contracts;
using Factory.Module.Execution.Features;
using Factory.Module.Execution.Features.Agents;
using Factory.Module.Execution.Features.Agents.ClaudeCode;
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

    public static IServiceCollection AddExecution(this IServiceCollection services, string? connectionString,
        AgentExecutables? executables = null)
        => services.AddFactoryDbContext<ExecutionDbContext>(connectionString, ExecutionDbContext.Schema)
            .AddSingleton(executables ?? new AgentExecutables())
            // One line per supported agent.
            .AddSingleton<ICodingAgent, ClaudeCodeAgent>()
            .AddSingleton<AgentProcesses>()
            .AddScoped<IAgentRuns, AgentRuns>()
            .AddSingleton<IImplementationWorkspace, ImplementationWorkspace>()
            .AddSingleton<IAgentRunner, MockAgentRunner>()
            .AddSingleton<IMockBillingProbe, MockBillingProbe>()
            .AddSingleton<IClaudePreflight, ClaudePreflight>()
            .AddScoped<CliRehearsal>()
            .AddScoped<ICliRehearsal>(p => p.GetRequiredService<CliRehearsal>())
            .AddScoped<IAttemptRegistry, StartAttemptHandler>()
            .AddScoped<IMockAttemptProcessor, MockAttemptProcessor>();
}
