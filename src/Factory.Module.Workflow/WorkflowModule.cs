using Factory.Infrastructure.Messaging;
using Factory.Infrastructure.Persistence;
using Factory.Module.Execution.Contracts;
using Factory.Module.Verification.Contracts;
using Factory.Module.Workflow.Contracts;
using Factory.Module.Workflow.Features;
using Factory.Module.Workflow.Features.Tasks;
using Factory.Module.Workflow.Persistence;
using Microsoft.Extensions.DependencyInjection;

namespace Factory.Module.Workflow;

public static class WorkflowModule
{
    public static IServiceCollection AddWorkflow(this IServiceCollection services, string? connectionString)
        => services.AddFactoryDbContext<WorkflowDbContext>(connectionString, WorkflowDbContext.Schema)
            .AddScoped<ITaskWorkflow, TaskWorkflow>()
            .AddScoped<ICandidateReview, CandidateReview>()
            .AddEventHandler<CandidateChecked, WorkflowDbContext, CandidateCheckedHandler>("workflow.candidate-checked")
            .AddScoped<ProviderAuthorization>()
            .AddScoped<IAttemptLaunchGate, AttemptLaunchGate>()
            .AddScoped<IContinuationDispatcher, ContinuationDispatcher>()
            .AddEventHandler<AttemptReported, WorkflowDbContext, AttemptReportedHandler>("workflow.attempt-reported")
            .AddScoped<TaskAdvance>()
            .AddScoped<IFactoryTasks, FactoryTasks>()
            .AddEventHandler<AgentRunEnded, WorkflowDbContext, AgentRunEndedHandler>("workflow.task-run-ended")
            .AddEventHandler<CandidateChecked, WorkflowDbContext, TaskCheckedHandler>("workflow.task-checked");
}
