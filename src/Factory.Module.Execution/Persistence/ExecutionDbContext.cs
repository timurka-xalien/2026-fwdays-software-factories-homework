using Factory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Factory.Module.Execution.Persistence;

internal sealed class ExecutionDbContext(DbContextOptions<ExecutionDbContext> options) : DbContext(options)
{
    internal const string Schema = "execution";
    internal DbSet<CliRun> CliRuns => Set<CliRun>();
    internal DbSet<Attempt> Attempts => Set<Attempt>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.MapSharedTablesForModule();

        var run = modelBuilder.Entity<CliRun>();
        run.ToTable("cli_runs");
        run.HasKey(x => x.AttemptId);
        run.HasOne<Attempt>().WithOne().HasForeignKey<CliRun>(x => x.AttemptId).OnDelete(DeleteBehavior.Restrict);
        run.Property(x => x.AttemptId).HasColumnName("attempt_id").ValueGeneratedNever();
        run.Property(x => x.RepositoryRoot).HasColumnName("repository_root");
        run.Property(x => x.StartingSha).HasColumnName("starting_sha");
        run.Property(x => x.Deadline).HasColumnName("deadline");
        run.Property(x => x.Pid).HasColumnName("pid");
        run.Property(x => x.CreationFileTime).HasColumnName("creation_file_time");
        run.Property(x => x.ImagePath).HasColumnName("image_path");
        run.Property(x => x.ToolPid).HasColumnName("tool_pid");
        run.Property(x => x.ToolCreationFileTime).HasColumnName("tool_creation_file_time");
        run.Property(x => x.ByteOffset).HasColumnName("byte_offset");
        run.Property(x => x.Records).HasColumnName("records");
        run.Property(x => x.SawSuccess).HasColumnName("saw_success");
        run.Property(x => x.CaptureGap).HasColumnName("capture_gap");
        run.Property(x => x.ExitCode).HasColumnName("exit_code");
        run.Property(x => x.Recovery).HasColumnName("recovery").HasConversion<string>();
        run.Property(x => x.RecoveredSha).HasColumnName("recovered_sha");
        run.Property(x => x.Publication).HasColumnName("publication").HasConversion<string>();
        run.Property(x => x.RemoteStartingSha).HasColumnName("remote_starting_sha");
        run.Property(x => x.RemoteObservedSha).HasColumnName("remote_observed_sha");
        run.Property(x => x.Draft).HasColumnName("draft").HasConversion<string>();
        run.Property(x => x.StartingDraftNumber).HasColumnName("starting_draft_number");
        run.Property(x => x.DraftNumber).HasColumnName("draft_number");
        run.Property(x => x.State).HasColumnName("state").HasConversion<string>();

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
