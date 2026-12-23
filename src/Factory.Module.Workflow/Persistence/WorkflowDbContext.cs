using Factory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Factory.Module.Workflow.Persistence;

internal sealed class WorkflowDbContext(DbContextOptions<WorkflowDbContext> options) : DbContext(options)
{
    internal const string Schema = "workflow";

    internal DbSet<WorkflowTask> Tasks => Set<WorkflowTask>();
    internal DbSet<Decision> Decisions => Set<Decision>();
    internal DbSet<Continuation> Continuations => Set<Continuation>();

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
        task.Property(x => x.QuestionId).HasColumnName("question_id");
        task.Property(x => x.Question).HasColumnName("question");

        var decision = modelBuilder.Entity<Decision>();
        decision.ToTable("human_decisions", table =>
            table.HasCheckConstraint("known_answer", "answer IN ('Continue', 'Cancel')"));
        decision.HasKey(x => x.QuestionId);
        decision.Property(x => x.QuestionId).HasColumnName("question_id").ValueGeneratedNever();
        decision.Property(x => x.Answer).HasColumnName("answer").HasConversion<string>();
        decision.Property(x => x.ConfigurationVersionId).HasColumnName("configuration_version_id");
        decision.Property(x => x.AnsweredAt).HasColumnName("answered_at").HasDefaultValueSql("statement_timestamp()");
        task.HasOne(x => x.Decision).WithOne()
            .HasPrincipalKey<WorkflowTask>(x => x.QuestionId).HasForeignKey<Decision>(x => x.QuestionId)
            .OnDelete(DeleteBehavior.Restrict);

        var continuation = modelBuilder.Entity<Continuation>();
        continuation.ToTable("continuations");
        continuation.HasKey(x => x.QuestionId);
        continuation.Property(x => x.QuestionId).HasColumnName("question_id").ValueGeneratedNever();
        continuation.HasOne<Decision>().WithOne().HasForeignKey<Continuation>(x => x.QuestionId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
