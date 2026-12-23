using Factory.Infrastructure.Local;
using Factory.Module.Execution.Contracts;
using Factory.Module.Projects.Contracts;
using Factory.Module.Verification.Contracts;
using Factory.Module.Workflow.Contracts;
using Factory.Module.Workflow.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Factory.Module.Workflow.Features;

internal sealed class CandidateReview(WorkflowDbContext db, IImplementationWorkspace workspace,
    IProjectRegistry projects, ICandidateVerifier verifier) : ICandidateReview
{
    public async Task<string> CaptureAsync(LocalRepository repository, Guid taskId, Guid attemptId,
        CancellationToken token)
    {
        var sha = await workspace.ReadHeadAsync(repository, taskId, token);
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var task = await db.LockAsync(taskId, token);
        if (task?.LatestRequest is not { } work || work.AttemptId != attemptId)
            throw new InvalidOperationException("Expected the latest attempt.");
        if (work.CandidateSha != null)
            return work.CandidateSha;
        if (task.Status != WorkflowStatus.MockCompleted)
            throw new InvalidOperationException("A completed synthetic attempt is required.");

        var current = await projects.GetCurrentAsync(task.ProjectId, token)
            ?? throw new InvalidOperationException("Project inactive.");
        work.CandidateSha = sha;
        work.VerificationVersionId = current.VersionId;
        task.Status = WorkflowStatus.AwaitingVerification;
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return sha;
    }

    public async Task CheckAsync(LocalRepository repository, Guid taskId, CancellationToken token)
    {
        var task = await db.Tasks.AsNoTracking().Include(t => t.Continuations)
            .SingleAsync(t => t.Id == taskId, token);
        if (task.Status != WorkflowStatus.AwaitingVerification)
            return;

        var work = task.LatestRequest!;
        var request = new VerificationRequest(task.ProjectId, taskId, work.AttemptId!.Value,
            work.VerificationVersionId!.Value, work.CandidateSha!);
        await verifier.VerifyAsync(repository, request, token);
    }
}
