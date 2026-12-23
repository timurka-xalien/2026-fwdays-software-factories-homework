using Factory.Infrastructure.Persistence;
using Factory.Module.Projects.Contracts;
using Factory.Module.Projects.Features;
using Factory.Module.Projects.Persistence;
using Microsoft.Extensions.DependencyInjection;

namespace Factory.Module.Projects;

public static class ProjectsModule
{
    public static IServiceCollection AddProjects(this IServiceCollection services, string? connectionString)
        => services.AddFactoryDbContext<ProjectsDbContext>(connectionString, ProjectsDbContext.Schema)
            .AddScoped<IProjectRegistry, ProjectRegistry>();
}
