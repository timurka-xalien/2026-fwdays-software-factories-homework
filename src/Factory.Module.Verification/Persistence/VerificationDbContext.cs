using Factory.Infrastructure.Persistence;
using Factory.Module.Verification.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Factory.Module.Verification.Persistence;

internal sealed class VerificationDbContext(DbContextOptions<VerificationDbContext> options) : DbContext(options)
{
    internal const string Schema = "verification";
    internal DbSet<VerificationReport> Reports => Set<VerificationReport>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.MapSharedTablesForModule();

        var report = modelBuilder.Entity<VerificationReport>();
        report.ToTable("reports");
        report.HasKey(x => x.AttemptId);
        report.Property(x => x.AttemptId).HasColumnName("attempt_id").ValueGeneratedNever();
        report.Property(x => x.ProjectId).HasColumnName("project_id");
        report.Property(x => x.TaskId).HasColumnName("task_id");
        report.Property(x => x.ConfigurationVersionId).HasColumnName("configuration_version_id");
        report.Property(x => x.CandidateSha).HasColumnName("candidate_sha");
        report.Property(x => x.RequirementsVersion).HasColumnName("requirements_version");
        report.Property(x => x.CheckerVersion).HasColumnName("checker_version");
        report.Property(x => x.Verdict).HasColumnName("verdict").HasConversion<string>();
        report.Property(x => x.Reason).HasColumnName("reason");
        report.Property(x => x.RecordedAt).HasColumnName("recorded_at");
        report.Property(x => x.EvidencePath).HasColumnName("evidence_path");
        report.Property(x => x.EvidenceSha256).HasColumnName("evidence_sha256");
        report.HasIndex(x => x.TaskId);
    }
}
