using Factory.Infrastructure.Persistence;
using Factory.Module.Workflow.Persistence;
using Microsoft.Extensions.DependencyInjection;

namespace Factory.Module.Workflow;

public static class WorkflowModule
{
    public static IServiceCollection AddWorkflow(this IServiceCollection services, string? connectionString)
        => services.AddFactoryDbContext<WorkflowDbContext>(connectionString, WorkflowDbContext.Schema);
}
