using Factory.Module.Execution.Contracts;
using Factory.Module.Projects.Contracts;
using Factory.Module.Workflow.Contracts;
using Factory.Module.Workflow.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Factory.Module.Workflow.Features;

internal sealed class ContinuationDispatcher(WorkflowDbContext db, IProjectRegistry projects,
    IAttemptRegistry attempts, ILogger<ContinuationDispatcher> logger) : IContinuationDispatcher
{
    public async Task DispatchPendingAsync(CancellationToken token)
    {
        var ready = await db.Tasks.Where(t => t.Status == WorkflowStatus.Ready)
            .Select(t => t.Id).ToListAsync(token);
        foreach (var id in ready)
        {
            try
            {
                await DispatchAsync(id, token);
            }
            catch (Exception error) when (!token.IsCancellationRequested)
            {
                logger.LogError("Dispatch failed for task {TaskId} ({ErrorType}). Will retry.", id, error.GetType().Name);
            }
            finally
            {
                db.ChangeTracker.Clear();
            }
        }
    }

    private async Task DispatchAsync(Guid taskId, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var task = await db.LockAsync(taskId, token);
        if (task?.Status != WorkflowStatus.Ready)
            return;
        var work = task.LatestRequest!;

        // Execution commits independently. Recover a lost reply before considering any new permission.
        var registered = await attempts.FindAsync(work.RequestId, token);
        if (registered is null)
        {
            var current = await projects.GetCurrentAsync(task.ProjectId, token);
            work.DispatchVersionId = current?.VersionId;
            work.DeniedBecause = CheckPermission(work, current?.Settings);
            if (work.DeniedBecause is null)
            {
                registered = await attempts.RegisterAsync(new AttemptRequest(work.RequestId, task.ProjectId,
                    task.Id, work.Number, work.Subscription, current!.VersionId), token);
            }
        }

        if (registered is null)
            task.Status = WorkflowStatus.Blocked;
        else
        {
            var request = registered.Request;
            if (request.TaskId != task.Id || request.ProjectId != task.ProjectId ||
                request.Number != work.Number || request.Subscription != work.Subscription)
                throw new InvalidOperationException("Registration does not match the scheduled work.");
            work.DispatchVersionId = request.ConfigurationVersionId;
            work.AttemptId = registered.AttemptId;
            task.Status = WorkflowStatus.AwaitingOutcome;
        }
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
    }

    private static Denial? CheckPermission(Continuation work, ProjectSettings? settings)
    {
        if (settings is null)
            return Denial.ProjectInactive;
        if (work.Number > settings.AttemptLimit)
            return Denial.AttemptLimit;
        if (settings.Billing != BillingMode.Subscription)
            return Denial.UnsupportedBilling;
        if (work.Subscription == MockSubscription.Secondary && !settings.AllowSecondaryMockSubscription)
            return Denial.SubscriptionRevoked;
        return null;
    }
}
