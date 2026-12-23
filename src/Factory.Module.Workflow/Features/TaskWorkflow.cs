using Factory.Module.Projects.Contracts;
using Factory.Module.Workflow.Contracts;
using Factory.Module.Workflow.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Factory.Module.Workflow.Features;

internal sealed class TaskWorkflow(WorkflowDbContext db, IProjectRegistry projects) : ITaskWorkflow
{
    public async Task<TaskCheckpoint> StartPausedAsync(Guid projectId, CancellationToken cancellationToken = default)
    {
        var current = await projects.GetCurrentAsync(projectId, cancellationToken)
            ?? throw new KeyNotFoundException($"No active project with ID {projectId}.");

        var task = new WorkflowTask
        {
            ProjectId = projectId,
            StartVersionId = current.VersionId,
            Question = "Continue this task?"
        };
        db.Tasks.Add(task);
        await db.SaveChangesAsync(cancellationToken);
        return task.ToContract();
    }

    public async Task<TaskCheckpoint?> GetAsync(Guid taskId, CancellationToken cancellationToken = default)
    {
        var task = await db.Tasks.AsNoTracking().Include(t => t.Decision)
            .SingleOrDefaultAsync(t => t.Id == taskId, cancellationToken);
        return task?.ToContract();
    }

    public async Task<AnswerResult> AnswerAsync(Guid taskId, Guid questionId, HumanAnswer answer,
        CancellationToken cancellationToken = default)
    {
        if (answer is not (HumanAnswer.Continue or HumanAnswer.Cancel))
            throw new ArgumentOutOfRangeException(nameof(answer));

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // Read the decision in a separate statement after the winning writer has committed.
        await db.Database.ExecuteSqlAsync(
            $"SELECT id FROM workflow.tasks WHERE id = {taskId} FOR UPDATE", cancellationToken);
        var task = await GetAsync(taskId, cancellationToken);
        if (task is null || task.QuestionId != questionId)
            return AnswerResult.QuestionNotFound;
        if (task.Status != WorkflowStatus.WaitingForHuman)
            return AnswerResult.AlreadyResolved;

        var current = await projects.GetCurrentAsync(task.ProjectId, cancellationToken);
        if (current is null)
            return AnswerResult.ProjectInactive;

        var decision = db.Decisions.Add(new Decision
        {
            QuestionId = questionId,
            Answer = answer,
            ConfigurationVersionId = current.VersionId
        });
        EntityEntry<Continuation>? continuation = null;
        if (answer == HumanAnswer.Continue)
            continuation = db.Continuations.Add(new Continuation { QuestionId = questionId });

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            // A rollback alone leaves failed inserts tracked. A later save must never apply this answer.
            if (continuation is not null)
                continuation.State = EntityState.Detached;
            decision.State = EntityState.Detached;
            throw;
        }

        return AnswerResult.Applied;
    }
}
