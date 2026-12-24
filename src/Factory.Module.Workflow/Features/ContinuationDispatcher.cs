using Factory.Infrastructure.Local;
using Factory.Module.Execution.Contracts;
using Factory.Module.Projects.Contracts;
using Factory.Module.Verification.Contracts;
using Factory.Module.Workflow.Contracts;
using Factory.Module.Workflow.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Factory.Module.Workflow.Features;

internal sealed class ContinuationDispatcher(WorkflowDbContext db, ProviderAuthorization authorization,
    IAttemptRegistry attempts, ICliRehearsal cli, ILogger<ContinuationDispatcher> logger) : IContinuationDispatcher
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
        await RegisterAsync(task, token);
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
    }

    public async Task RunLocalRepairAsync(Guid taskId, CancellationToken token)
    {
        Guid attemptId;
        LocalRepository repository;
        await using (var transaction = await db.Database.BeginTransactionAsync(token))
        {
            var task = await db.LockAsync(taskId, token);
            if (task?.Status is not (WorkflowStatus.Ready or WorkflowStatus.AwaitingOutcome) ||
                task.LatestRequest is not { Reaction: null } work ||
                task.Continuations.SingleOrDefault(c => c.Number == work.Number - 1) is not
                    { Reaction: Reaction.VerifyRecovered, AttemptId: Guid priorId, CandidateSha: string sha,
                      VerdictVersionId: not null } previous || !previous.WasCheckedWith(CheckVersions.TwoFileDotnetV1))
                return;

            var prior = await cli.FindReconciledAsync(taskId, priorId, token);
            if (prior is not { LocalWriter: true } || prior.CandidateSha != sha)
                return;
            repository = new LocalRepository(prior.RepositoryRoot);
            if (task.Status == WorkflowStatus.Ready)
            {
                await RegisterAsync(task, token, VerificationProfile.TwoFileDotnetV1);
                await db.SaveChangesAsync(token);
            }
            await transaction.CommitAsync(token);
            if (task.Status != WorkflowStatus.AwaitingOutcome || work.AttemptId is not Guid id)
                return;
            attemptId = id;
        }

        // Release the task lock before Execution claims the attempt and calls back into the launch gate.
        await cli.RunCandidateAsync(attemptId, repository, DateTimeOffset.UtcNow.AddMinutes(1), token);
    }

    private async Task RegisterAsync(WorkflowTask task, CancellationToken token, VerificationProfile? requiredProfile = null)
    {
        var work = task.LatestRequest!;

        // Execution commits independently. Recover a lost reply before considering any new permission.
        var registered = await attempts.FindAsync(work.RequestId, token);
        if (registered is null)
        {
            if (await authorization.CheckRegistrationAsync(task, work, requiredProfile, token) is Guid versionId)
            {
                registered = await attempts.RegisterAsync(new AttemptRequest(work.RequestId, task.ProjectId,
                    task.Id, work.Number, work.Subscription, versionId), token);
            }
        }

        if (registered != null)
        {
            var request = registered.Request;
            if (request.TaskId != task.Id || request.ProjectId != task.ProjectId ||
                request.Number != work.Number || request.Subscription != work.Subscription)
                throw new InvalidOperationException("Registration does not match the scheduled work.");
            // A successful recheck can lose its acknowledgement after a previous denial.
            work.DeniedBecause = null;
            work.DispatchVersionId = request.ConfigurationVersionId;
            work.AttemptId = registered.AttemptId;
            task.Status = WorkflowStatus.AwaitingOutcome;
        }
    }
}
