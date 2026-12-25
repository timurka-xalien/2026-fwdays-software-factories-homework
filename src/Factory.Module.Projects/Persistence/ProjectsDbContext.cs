using System.Text.Json;
using Factory.Infrastructure.Persistence;
using Factory.Module.Projects.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Factory.Module.Projects.Persistence;

internal sealed class ProjectsDbContext(DbContextOptions<ProjectsDbContext> options) : DbContext(options)
{
    internal const string Schema = "projects";

    internal DbSet<Project> Projects => Set<Project>();
    internal DbSet<ConfigurationVersion> Versions => Set<ConfigurationVersion>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.MapSharedTablesForModule();

        var project = modelBuilder.Entity<Project>();
        project.ToTable("projects");
        project.HasKey(x => x.Id);
        project.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        project.Property(x => x.Name).HasColumnName("name");
        project.Property(x => x.ArchivedAt).HasColumnName("archived_at");

        var version = modelBuilder.Entity<ConfigurationVersion>();
        version.ToTable("configuration_versions", table =>
            table.HasCheckConstraint("positive_attempt_limit", "attempt_limit > 0"));
        version.HasKey(x => x.Id);
        version.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        version.Property(x => x.ProjectId).HasColumnName("project_id");
        version.Property(x => x.Revision).HasColumnName("revision");
        version.Property(x => x.RecordedAt).HasColumnName("recorded_at").HasDefaultValueSql("statement_timestamp()");
        version.Property(x => x.AttemptLimit).HasColumnName("attempt_limit");
        version.Property(x => x.Billing).HasColumnName("billing").HasConversion<string>();
        version.Property(x => x.OnQuotaExhaustion).HasColumnName("on_quota_exhaustion").HasConversion<string>();
        version.Property(x => x.AllowSecondaryMockSubscription).HasColumnName("allow_secondary_mock_subscription");
        version.Property(x => x.Verification).HasColumnName("verification_profile").HasConversion<string>();
        version.Property(x => x.Source).HasColumnName("source").HasColumnType("jsonb").HasConversion(
            source => JsonSerializer.Serialize(source, JsonSerializerOptions.Web),
            json => JsonSerializer.Deserialize<ProjectSource>(json, JsonSerializerOptions.Web)!);
        version.Property(x => x.Agent).HasColumnName("agent").HasColumnType("jsonb").HasConversion(
            agent => JsonSerializer.Serialize(agent, JsonSerializerOptions.Web),
            json => JsonSerializer.Deserialize<AgentSettings>(json, JsonSerializerOptions.Web)!);
        version.HasIndex(x => new { x.ProjectId, x.Revision }).IsUnique();
        version.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
    }
}
