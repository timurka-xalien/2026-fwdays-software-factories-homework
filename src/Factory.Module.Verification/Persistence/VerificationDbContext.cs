using Factory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Factory.Module.Verification.Persistence;

internal sealed class VerificationDbContext(DbContextOptions<VerificationDbContext> options) : DbContext(options)
{
    internal const string Schema = "verification";

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.MapSharedTablesForModule();
    }
}
