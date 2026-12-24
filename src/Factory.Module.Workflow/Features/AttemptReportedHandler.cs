using Factory.Infrastructure.Messaging;
using Factory.Module.Execution.Contracts;
using Factory.Module.Projects.Contracts;
using Factory.Module.Workflow.Contracts;
using Factory.Module.Workflow.Persistence;

namespace Factory.Module.Workflow.Features;

internal sealed class AttemptReportedHandler(IProjectRegistry projects, ICliRehearsal cli)
    : IEventHandler<AttemptReported, WorkflowDbContext>
{
    public async Task HandleAsync(WorkflowDbContext db, AttemptReported message, EventEnvelope envelope,
        CancellationToken cancellationToken)
    {
        var context = envelope.Context;
        if (context.TaskId is not Guid taskId || context.AttemptId is not Guid attemptId)
            throw new InvalidOperationException("Missing attempt identity.");
        var task = await db.LockAsync(taskId, cancellationToken);
        var work = task?.Continuations.SingleOrDefault(c => c.RequestId == context.CausationId);
        if (task is null || task.ProjectId != context.ProjectId || work is null ||
            work.AttemptId != attemptId || work.DispatchVersionId != context.ConfigurationVersionId)
        {
            // The execution commit may be visible before Workflow has recovered a lost reply.
            // Roll back the Inbox claim so the next poll can try again.
            throw new InvalidOperationException("No matching acknowledged registration.");
        }

        if (work.Reaction != null || task.LatestRequest != work || task.Status != WorkflowStatus.AwaitingOutcome)
            return;

        var current = await projects.GetCurrentAsync(task.ProjectId, cancellationToken);
        work.ReactionVersionId = current?.VersionId;
        if (current is null)
        {
            work.Reaction = Reaction.ProjectInactive;
            task.Status = WorkflowStatus.Blocked;
            return;
        }

        switch (message.Outcome)
        {
            case AttemptOutcome.Completed when message.ExpectsCandidate:
            case AttemptOutcome.Interrupted:
                var recovery = await cli.FindReconciledAsync(taskId, attemptId, cancellationToken);
                if (recovery?.CandidateSha is { } sha)
                {
                    // Persist the request with the Inbox claim. A restart must never recapture a moving branch.
                    work.Reaction = Reaction.VerifyRecovered;
                    work.CandidateSha = sha;
                    work.VerificationVersionId = current.VersionId;
                    task.Status = WorkflowStatus.AwaitingVerification;
                    break;
                }
                if (recovery != null)
                {
                    work.Reaction = Reaction.Retry;
                    task.Schedule(work.Subscription);
                    break;
                }

                var completed = message.Outcome == AttemptOutcome.Completed;
                work.Reaction = completed ? Reaction.ReviewCandidate : Reaction.ReviewInterruption;
                task.Ask(QuestionKind.Recovery, completed
                    ? "The CLI completed but the factory could not confirm its changes. Inspect the attempt. Stop this task?"
                    : "Execution was interrupted. Inspect process ownership and workspace changes. Stop this task?", work.Number);
                break;
            case AttemptOutcome.Completed:
                work.Reaction = Reaction.MockCompleted;
                task.Status = WorkflowStatus.MockCompleted;
                break;
            case AttemptOutcome.Failed:
                work.Reaction = Reaction.Retry;
                task.Schedule(work.Subscription);
                break;
            case AttemptOutcome.QuotaExhausted:
                ApplyQuotaPolicy(task, work, current.Settings);
                break;
            default:
                throw new InvalidOperationException("Unknown attempt outcome.");
        }
    }

    private static void ApplyQuotaPolicy(WorkflowTask task, Continuation work, ProjectSettings settings)
    {
        switch (settings.OnQuotaExhaustion)
        {
            case QuotaPolicy.Stop:
                work.Reaction = Reaction.Stop;
                task.Status = WorkflowStatus.Stopped;
                break;
            case QuotaPolicy.WaitForReset:
                work.Reaction = Reaction.WaitForReset;
                task.Status = WorkflowStatus.WaitingForReset;
                break;
            case QuotaPolicy.SwitchProvider when QuotaChoices.Alternative(work.Subscription, settings) is { } alternative:
                work.Reaction = Reaction.SwitchProvider;
                task.Schedule(alternative);
                break;
            default:
                // A switch policy alone grants no permission to share work with another provider.
                work.Reaction = Reaction.AskHuman;
                task.Ask(QuestionKind.Quota, "Subscription quota exhausted. How should this task proceed?", work.Number);
                break;
        }
    }
}
