using Factory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Factory.Module.Execution.Persistence;

internal sealed class ExecutionDbContext(DbContextOptions<ExecutionDbContext> options) : DbContext(options)
{
    internal const string Schema = "execution";
    internal DbSet<CliRun> CliRuns => Set<CliRun>();
    internal DbSet<Attempt> Attempts => Set<Attempt>();
    internal DbSet<AgentRun> AgentRuns => Set<AgentRun>();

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

        var agent = modelBuilder.Entity<AgentRun>();
        agent.ToTable("agent_runs");
        agent.HasKey(x => x.Id);
        agent.Ignore(x => x.Directory).Ignore(x => x.WorkDirectory).Ignore(x => x.Branch)
            .Ignore(x => x.TaskDirectory).Ignore(x => x.CandidateRepository).Ignore(x => x.Ended);
        agent.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        agent.Property(x => x.ProjectId).HasColumnName("project_id");
        agent.Property(x => x.ConfigurationVersionId).HasColumnName("configuration_version_id");
        agent.Property(x => x.Agent).HasColumnName("agent");
        agent.Property(x => x.Billing).HasColumnName("billing").HasConversion<string>();
        agent.Property(x => x.TimeLimit).HasColumnName("time_limit");
        agent.Property(x => x.Task).HasColumnName("task");
        agent.Property(x => x.Repository).HasColumnName("repository");
        agent.Property(x => x.Base).HasColumnName("base");
        agent.Property(x => x.DataDirectory).HasColumnName("data_directory");
        agent.Property(x => x.TaskId).HasColumnName("task_id");
        agent.Property(x => x.ReplyOnly).HasColumnName("reply_only");
        agent.Property(x => x.State).HasColumnName("state").HasConversion<string>();
        agent.Property(x => x.Model).HasColumnName("model");
        agent.Property(x => x.StartingSha).HasColumnName("starting_sha");
        agent.Property(x => x.Baseline).HasColumnName("baseline");
        agent.Property(x => x.Deadline).HasColumnName("deadline");
        agent.Property(x => x.Pid).HasColumnName("pid");
        agent.Property(x => x.ProcessStarted).HasColumnName("process_started");
        agent.Property(x => x.ProcessScope).HasColumnName("process_scope");
        agent.Property(x => x.StopRequestedAt).HasColumnName("stop_requested_at");
        agent.Property(x => x.Ending).HasColumnName("ending").HasConversion<string>();
        agent.Property(x => x.OutputOffset).HasColumnName("output_offset");
        agent.Property(x => x.SessionId).HasColumnName("session_id");
        agent.Property(x => x.Extensions).HasColumnName("extensions");
        agent.Property(x => x.Succeeded).HasColumnName("succeeded");
        agent.Property(x => x.Message).HasColumnName("message");
        agent.Property(x => x.CostUsd).HasColumnName("cost_usd");
        agent.Property(x => x.InputTokens).HasColumnName("input_tokens");
        agent.Property(x => x.OutputTokens).HasColumnName("output_tokens");
        agent.Property(x => x.Turns).HasColumnName("turns");
        agent.Property(x => x.ExitCode).HasColumnName("exit_code");
        agent.Property(x => x.CommitSha).HasColumnName("commit_sha");
        agent.Property(x => x.Problems).HasColumnName("problems");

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
