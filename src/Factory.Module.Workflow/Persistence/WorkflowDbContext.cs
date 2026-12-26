using Factory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Factory.Module.Workflow.Persistence;

internal sealed class WorkflowDbContext(DbContextOptions<WorkflowDbContext> options) : DbContext(options)
{
    internal const string Schema = "workflow";

    internal DbSet<AuthorizationCheck> AuthorizationChecks => Set<AuthorizationCheck>();
    internal DbSet<WorkflowTask> Tasks => Set<WorkflowTask>();
    internal DbSet<FactoryTask> FactoryTasks => Set<FactoryTask>();

    // All writers serialize on the same task before reading its current checkpoint.
    internal async Task<WorkflowTask?> LockAsync(Guid taskId, CancellationToken token)
    {
        // A previous rejected answer in this scope may still have the old checkpoint tracked.
        ChangeTracker.Clear();
        await Database.ExecuteSqlAsync($"SELECT id FROM workflow.tasks WHERE id = {taskId} FOR UPDATE", token);
        return await Tasks.Include(t => t.Questions).ThenInclude(q => q.Decision)
            .Include(t => t.Continuations).AsSplitQuery().SingleOrDefaultAsync(t => t.Id == taskId, token);
    }

    internal async Task<FactoryTask?> LockFactoryTaskAsync(Guid taskId, CancellationToken token)
    {
        ChangeTracker.Clear();
        await Database.ExecuteSqlAsync($"SELECT id FROM workflow.agent_tasks WHERE id = {taskId} FOR UPDATE", token);
        return await FactoryTasks.Include(t => t.Attempts).Include(t => t.Questions).AsSplitQuery()
            .SingleOrDefaultAsync(t => t.Id == taskId, token);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.MapSharedTablesForModule();

        var task = modelBuilder.Entity<WorkflowTask>();
        task.ToTable("tasks");
        task.HasKey(x => x.Id);
        task.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        task.Property(x => x.ProjectId).HasColumnName("project_id");
        task.Property(x => x.StartVersionId).HasColumnName("start_version_id");
        task.Property(x => x.StartedAt).HasColumnName("started_at").HasDefaultValueSql("statement_timestamp()");
        task.Property(x => x.Status).HasColumnName("status").HasConversion<string>();
        task.Ignore(x => x.LatestRequest);
        task.Ignore(x => x.LatestQuestion);

        var question = modelBuilder.Entity<Question>();
        question.ToTable("questions");
        question.HasKey(x => x.Id);
        question.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        question.Property(x => x.TaskId).HasColumnName("task_id");
        question.Property(x => x.AfterAttempt).HasColumnName("after_attempt");
        question.Property(x => x.Sequence).HasColumnName("sequence");
        question.Property(x => x.Kind).HasColumnName("kind").HasConversion<string>();
        question.Property(x => x.Prompt).HasColumnName("prompt");
        question.HasIndex(x => new { x.TaskId, x.Sequence }).IsUnique();
        task.HasMany(x => x.Questions).WithOne().HasForeignKey(x => x.TaskId).OnDelete(DeleteBehavior.Restrict);

        var decision = modelBuilder.Entity<Decision>();
        decision.ToTable("human_decisions", table =>
            table.HasCheckConstraint("known_answer", "answer IN ('Continue', 'Cancel', 'WaitForReset', 'SwitchProvider', 'Stop', 'Recheck')"));
        decision.HasKey(x => x.QuestionId);
        decision.Property(x => x.QuestionId).HasColumnName("question_id").ValueGeneratedNever();
        decision.Property(x => x.Answer).HasColumnName("answer").HasConversion<string>();
        decision.Property(x => x.ConfigurationVersionId).HasColumnName("configuration_version_id");
        decision.Property(x => x.AnsweredAt).HasColumnName("answered_at").HasDefaultValueSql("statement_timestamp()");
        question.HasOne(x => x.Decision).WithOne().HasForeignKey<Decision>(x => x.QuestionId)
            .OnDelete(DeleteBehavior.Restrict);

        var check = modelBuilder.Entity<AuthorizationCheck>();
        check.ToTable("authorization_checks");
        check.HasKey(x => x.Id);
        check.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        check.Property(x => x.RequestId).HasColumnName("request_id");
        check.Property(x => x.AttemptId).HasColumnName("attempt_id");
        check.Property(x => x.ConfigurationVersionId).HasColumnName("configuration_version_id");
        check.Property(x => x.Subscription).HasColumnName("subscription").HasConversion<string>();
        check.Property(x => x.Stage).HasColumnName("stage").HasConversion<string>();
        check.Property(x => x.Result).HasColumnName("result").HasConversion<string>();
        check.Property(x => x.CheckedAt).HasColumnName("checked_at").HasDefaultValueSql("clock_timestamp()");
        check.HasOne<Continuation>().WithMany().HasForeignKey(x => x.RequestId).OnDelete(DeleteBehavior.Restrict);

        var continuation = modelBuilder.Entity<Continuation>();
        continuation.ToTable("continuations");
        continuation.HasKey(x => x.RequestId);
        continuation.Property(x => x.RequestId).HasColumnName("request_id").ValueGeneratedNever();
        continuation.Property(x => x.TaskId).HasColumnName("task_id");
        continuation.Property(x => x.Number).HasColumnName("number");
        continuation.Property(x => x.Subscription).HasColumnName("subscription").HasConversion<string>();
        continuation.Property(x => x.AttemptId).HasColumnName("attempt_id");
        continuation.Property(x => x.DispatchVersionId).HasColumnName("dispatch_version_id");
        continuation.Property(x => x.DeniedBecause).HasColumnName("denied_because").HasConversion<string>();
        continuation.Property(x => x.Reaction).HasColumnName("reaction").HasConversion<string>();
        continuation.Property(x => x.ReactionVersionId).HasColumnName("reaction_version_id");
        continuation.Property(x => x.ResetVersionId).HasColumnName("reset_version_id");
        continuation.Property(x => x.CandidateSha).HasColumnName("candidate_sha");
        continuation.Property(x => x.VerificationVersionId).HasColumnName("verification_version_id");
        continuation.Property(x => x.RequirementsVersion).HasColumnName("requirements_version");
        continuation.Property(x => x.CheckerVersion).HasColumnName("checker_version");
        continuation.Property(x => x.VerdictVersionId).HasColumnName("verdict_version_id");
        continuation.HasIndex(x => new { x.TaskId, x.Number }).IsUnique();
        continuation.HasIndex(x => x.AttemptId).IsUnique();
        task.HasMany(x => x.Continuations).WithOne().HasForeignKey(x => x.TaskId).OnDelete(DeleteBehavior.Restrict);

        MapFactoryTasks(modelBuilder);
    }

    private static void MapFactoryTasks(ModelBuilder modelBuilder)
    {
        var task = modelBuilder.Entity<FactoryTask>();
        task.ToTable("agent_tasks");
        task.HasKey(x => x.Id);
        task.Ignore(x => x.LatestAttempt).Ignore(x => x.OpenQuestion);
        task.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        task.Property(x => x.ProjectId).HasColumnName("project_id");
        task.Property(x => x.CreatedVersionId).HasColumnName("created_version_id");
        task.Property(x => x.Kind).HasColumnName("kind").HasConversion<string>();
        task.Property(x => x.Text).HasColumnName("text");
        task.Property(x => x.DataDirectory).HasColumnName("data_directory");
        task.Property(x => x.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("statement_timestamp()");
        task.Property(x => x.Stage).HasColumnName("stage").HasConversion<string>();
        task.Property(x => x.State).HasColumnName("state").HasConversion<string>();
        task.Property(x => x.BaseSha).HasColumnName("base_sha");
        task.Property(x => x.BaselineEvidence).HasColumnName("baseline_evidence");
        task.Property(x => x.GrantedAttempts).HasColumnName("granted_attempts");
        task.Property(x => x.Draft).HasColumnName("draft");
        task.Property(x => x.HoldoutTaskId).HasColumnName("holdout_task_id");
        task.Property(x => x.HoldoutVersion).HasColumnName("holdout_version");

        var attempt = modelBuilder.Entity<TaskAttempt>();
        attempt.ToTable("agent_attempts");
        attempt.HasKey(x => x.Id);
        attempt.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        attempt.Property(x => x.TaskId).HasColumnName("task_id");
        attempt.Property(x => x.Number).HasColumnName("number");
        attempt.Property(x => x.SinceSha).HasColumnName("since_sha");
        attempt.Property(x => x.CheckFailure).HasColumnName("check_failure");
        attempt.Property(x => x.ConfigurationVersionId).HasColumnName("configuration_version_id");
        attempt.Property(x => x.RunState).HasColumnName("run_state").HasConversion<string>();
        attempt.Property(x => x.Problems).HasColumnName("problems");
        attempt.Property(x => x.CommitSha).HasColumnName("commit_sha");
        attempt.Property(x => x.CheckId).HasColumnName("check_id");
        attempt.Property(x => x.VerificationVersionId).HasColumnName("verification_version_id");
        attempt.Property(x => x.RequirementsVersion).HasColumnName("requirements_version");
        attempt.Property(x => x.CheckerVersion).HasColumnName("checker_version");
        attempt.Property(x => x.Verdict).HasColumnName("verdict").HasConversion<string>();
        attempt.Property(x => x.VerdictReason).HasColumnName("verdict_reason");
        attempt.Property(x => x.CheckEvidence).HasColumnName("check_evidence");
        attempt.HasIndex(x => new { x.TaskId, x.Number }).IsUnique();
        task.HasMany(x => x.Attempts).WithOne().HasForeignKey(x => x.TaskId).OnDelete(DeleteBehavior.Restrict);

        var question = modelBuilder.Entity<TaskQuestion>();
        question.ToTable("agent_questions");
        question.HasKey(x => x.Id);
        question.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        question.Property(x => x.TaskId).HasColumnName("task_id");
        question.Property(x => x.Sequence).HasColumnName("sequence");
        question.Property(x => x.Kind).HasColumnName("kind").HasConversion<string>();
        question.Property(x => x.Prompt).HasColumnName("prompt");
        question.Property(x => x.Answer).HasColumnName("answer").HasConversion<string>();
        question.Property(x => x.Comment).HasColumnName("comment");
        question.Property(x => x.AnswerVersionId).HasColumnName("answer_version_id");
        question.Property(x => x.AnsweredAt).HasColumnName("answered_at");
        question.HasIndex(x => new { x.TaskId, x.Sequence }).IsUnique();
        task.HasMany(x => x.Questions).WithOne().HasForeignKey(x => x.TaskId).OnDelete(DeleteBehavior.Restrict);
    }
}
