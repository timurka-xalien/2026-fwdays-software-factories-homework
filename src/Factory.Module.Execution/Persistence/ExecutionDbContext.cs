using Factory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Factory.Module.Execution.Persistence;

internal sealed class ExecutionDbContext(DbContextOptions<ExecutionDbContext> options) : DbContext(options)
{
    internal const string Schema = "execution";
    internal DbSet<Attempt> Attempts => Set<Attempt>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.MapSharedTablesForModule();

        var attempt = modelBuilder.Entity<Attempt>();
        attempt.ToTable("attempts");
        attempt.HasKey(x => x.Id);
        attempt.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        attempt.Property(x => x.RequestId).HasColumnName("request_id");
        attempt.Property(x => x.ProjectId).HasColumnName("project_id");
        attempt.Property(x => x.TaskId).HasColumnName("task_id");
        attempt.Property(x => x.Number).HasColumnName("number");
        attempt.Property(x => x.Subscription).HasColumnName("subscription").HasConversion<string>();
        attempt.Property(x => x.ConfigurationVersionId).HasColumnName("configuration_version_id");
        attempt.Property(x => x.RegisteredAt).HasColumnName("registered_at").HasDefaultValueSql("statement_timestamp()");
        attempt.Property(x => x.Outcome).HasColumnName("outcome").HasConversion<string>();
        attempt.HasIndex(x => x.RequestId).IsUnique();
        attempt.HasIndex(x => new { x.TaskId, x.Number }).IsUnique();
    }
}
