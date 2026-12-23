using Factory.Infrastructure.Persistence;
using Factory.Module.Execution.Persistence;
using Microsoft.Extensions.DependencyInjection;

namespace Factory.Module.Execution;

public static class ExecutionModule
{
    public static IServiceCollection AddExecution(this IServiceCollection services, string? connectionString)
        => services.AddFactoryDbContext<ExecutionDbContext>(connectionString, ExecutionDbContext.Schema);
}
