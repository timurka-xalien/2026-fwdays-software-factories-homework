using Microsoft.EntityFrameworkCore;

namespace Factory.Infrastructure.Persistence;

internal sealed class InfrastructureDbContext(DbContextOptions<InfrastructureDbContext> options) : DbContext(options)
{
    internal const string Schema = "infrastructure";

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.MapSharedTablesForOwner();
    }
}
