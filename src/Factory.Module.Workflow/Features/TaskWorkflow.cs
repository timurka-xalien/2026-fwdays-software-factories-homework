using Factory.Module.Execution.Contracts;
using Factory.Module.Projects.Contracts;
using Factory.Module.Workflow.Contracts;
using Factory.Module.Workflow.Persistence;
using Microsoft.EntityFrameworkCore;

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
            StartVersionId = current.VersionId
        };
        task.Ask(QuestionKind.Start, "Continue this task?", 0);
        db.Tasks.Add(task);
        await SaveAsync(cancellationToken);
        return Checkpoint(task, false);
    }

    public async Task<TaskCheckpoint?> GetAsync(Guid taskId, CancellationToken cancellationToken = default)
    {
        var task = await db.Tasks.AsNoTracking()
            .Include(t => t.Questions.OrderByDescending(q => q.Sequence).Take(1)).ThenInclude(q => q.Decision)
            .Include(t => t.Continuations.OrderByDescending(c => c.Number).Take(2))
            .AsSingleQuery().SingleOrDefaultAsync(t => t.Id == taskId, cancellationToken);
        if (task is null)
            return null;

        var canSwitch = false;
        if (task.Status == WorkflowStatus.WaitingForHuman && task.LatestQuestion.Kind == QuestionKind.Quota)
        {
            var current = await projects.GetCurrentAsync(task.ProjectId, cancellationToken);
            canSwitch = current != null && QuotaChoices.Alternative(task.LatestRequest!.Subscription, current.Settings) != null;
        }
        return Checkpoint(task, canSwitch);
    }

    private static TaskCheckpoint Checkpoint(WorkflowTask task, bool canSwitch)
    {
        var question = task.LatestQuestion;
        var decision = question.Decision;
        return new(task.Id, task.ProjectId, task.StartVersionId, task.StartedAt, question.Id, question.Prompt,
            decision is null ? null : new HumanDecision(decision.Answer, decision.ConfigurationVersionId, decision.AnsweredAt),
            task.Status, task.LatestQuestion.Kind,
            task.Continuations.Where(c => c.AttemptId != null).MaxBy(c => c.Number)?.AttemptId, canSwitch,
            task.LatestRequest?.CandidateSha, task.LatestRequest?.RequirementsVersion, task.LatestRequest?.CheckerVersion);
    }

    public async Task<AnswerResult> AnswerAsync(Guid taskId, Guid questionId, HumanAnswer answer,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(answer))
            throw new ArgumentOutOfRangeException(nameof(answer));

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var task = await db.LockAsync(taskId, cancellationToken);
        var question = task?.Questions.SingleOrDefault(q => q.Id == questionId);
        if (task is null || question is null)
            return AnswerResult.QuestionNotFound;
        if (question.Decision != null || task.Status != WorkflowStatus.WaitingForHuman || task.LatestQuestion != question)
            return AnswerResult.AlreadyResolved;

        var current = await projects.GetCurrentAsync(task.ProjectId, cancellationToken);
        if (current is null)
            return AnswerResult.ProjectInactive;

        switch (answer)
        {
            case HumanAnswer.Recheck when question.Kind is QuestionKind.Authorization or QuestionKind.Configuration:
                // Restore the pending work. The next dispatch or launch must check it again.
                task.Status = task.LatestRequest!.AttemptId == null ? WorkflowStatus.Ready : WorkflowStatus.AwaitingOutcome;
                break;
            case HumanAnswer.Continue when question.Kind == QuestionKind.Start:
                task.Schedule(MockSubscription.Primary, questionId);
                break;
            case HumanAnswer.Cancel when question.Kind == QuestionKind.Start:
                task.Status = WorkflowStatus.Cancelled;
                break;
            case HumanAnswer.SwitchProvider when question.Kind == QuestionKind.Quota:
                var alternative = QuotaChoices.Alternative(task.LatestRequest!.Subscription, current.Settings);
                if (alternative is null)
                    return AnswerResult.AnswerNotAllowed;
                task.Schedule(alternative.Value, questionId);
                break;
            case HumanAnswer.WaitForReset when question.Kind == QuestionKind.Quota:
                task.Status = WorkflowStatus.WaitingForReset;
                break;
            case HumanAnswer.Stop when question.Kind is QuestionKind.Quota or QuestionKind.Recovery
                or QuestionKind.Authorization or QuestionKind.Configuration:
                task.Status = WorkflowStatus.Stopped;
                break;
            default:
                return AnswerResult.AnswerNotAllowed;
        }

        question.Decision = new Decision { Answer = answer, ConfigurationVersionId = current.VersionId };
        await SaveAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return AnswerResult.Applied;
    }

    public async Task<bool> ConfirmMockResetAsync(Guid taskId, Guid exhaustedAttemptId,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var task = await db.LockAsync(taskId, cancellationToken);
        if (task?.Status != WorkflowStatus.WaitingForReset || task.LatestRequest?.AttemptId != exhaustedAttemptId)
            return false;

        var current = await projects.GetCurrentAsync(task.ProjectId, cancellationToken);
        if (current is null)
            return false;
        task.LatestRequest.ResetVersionId = current.VersionId;
        task.Schedule(task.LatestRequest.Subscription);
        await SaveAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    private async Task SaveAsync(CancellationToken token)
    {
        try
        {
            await db.SaveChangesAsync(token);
        }
        finally
        {
            // A later save must never apply a rolled-back answer.
            db.ChangeTracker.Clear();
        }
    }
}
