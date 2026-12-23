using Factory.Infrastructure.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Factory.Infrastructure.Persistence;

public static class PersistenceRegistration
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, string? connectionString)
        => services.AddFactoryDbContext<InfrastructureDbContext>(connectionString, InfrastructureDbContext.Schema)
            .AddLogging()
            .AddScoped<IOutboxDispatcher, OutboxDispatcher>();

    public static IServiceCollection AddFactoryDbContext<TContext>(
        this IServiceCollection services, string? connectionString, string schema) where TContext : DbContext
        => services.AddDbContext<TContext>(options => options.UseNpgsql(connectionString,
            postgres => postgres.MigrationsHistoryTable("migration_history", schema)));
}
