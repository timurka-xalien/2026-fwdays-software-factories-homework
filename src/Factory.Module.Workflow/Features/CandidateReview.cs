using Factory.Infrastructure.Local;
using Factory.Infrastructure.Persistence;
using Factory.Module.Execution.Contracts;
using Factory.Module.Projects.Contracts;
using Factory.Module.Verification.Contracts;
using Factory.Module.Workflow.Contracts;
using Factory.Module.Workflow.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Factory.Module.Workflow.Features;

internal sealed class CandidateReview(WorkflowDbContext db, IImplementationWorkspace workspace,
    IProjectRegistry projects, ICandidateVerifier verifier, ICliRehearsal cli, ILogger<CandidateReview> logger)
    : ICandidateReview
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
        task.CaptureCandidate(sha, current);
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return sha;
    }

    public async Task CheckRecoveredAsync(CancellationToken token)
    {
        var pending = await db.Tasks.AsNoTracking()
            .Where(t => t.Status == WorkflowStatus.AwaitingVerification)
            .Select(t => t.Continuations.OrderByDescending(c => c.Number).First())
            .ToListAsync(token);
        foreach (var work in pending.Where(c => c.Reaction == Reaction.VerifyRecovered))
        {
            try
            {
                await CheckOneAsync(work.TaskId, work.AttemptId!.Value, token);
            }
            catch (Exception error) when (!token.IsCancellationRequested)
            {
                logger.LogError("Recovered attempt {AttemptId} check failed ({ErrorType}). Will retry.",
                    work.AttemptId, error.GetType().Name);
            }
        }
    }

    private async Task CheckOneAsync(Guid taskId, Guid attemptId, CancellationToken token)
    {
        // Serialize competing recovery workers without keeping a database transaction open across the build.
        await using var claim = await PostgresSessionLock.TryAcquireAsync(db, $"factory.recovered.{attemptId:N}", token);
        if (claim == null || await verifier.FindAsync(attemptId, token) != null)
            return; // Another check is active or CandidateChecked is already in the Outbox.
        await VerifyRecoveredAsync(taskId, attemptId, token);
    }

    private async Task VerifyRecoveredAsync(Guid taskId, Guid attemptId, CancellationToken token)
    {
        var task = await PendingAsync(taskId, token);
        if (task?.LatestRequest is not { Reaction: Reaction.VerifyRecovered } work || work.AttemptId != attemptId)
            return;

        var run = await cli.FindReconciledAsync(taskId, attemptId, token);
        if (run == null || run.CandidateSha != work.CandidateSha ||
            !Directory.Exists(Path.Combine(run.RepositoryRoot, "owner", ".git")))
        {
            await PauseForMissingEvidenceAsync(taskId, attemptId, token);
            return;
        }
        await VerifyAsync(new LocalRepository(run.RepositoryRoot), task, token);
    }

    private async Task PauseForMissingEvidenceAsync(Guid taskId, Guid attemptId, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var task = await db.LockAsync(taskId, token);
        if (task?.Status != WorkflowStatus.AwaitingVerification || task.LatestRequest?.AttemptId != attemptId)
            return;

        var current = await projects.GetCurrentAsync(task.ProjectId, token);
        task.LatestRequest.VerdictVersionId = current?.VersionId;
        task.Status = current == null ? WorkflowStatus.Blocked : WorkflowStatus.NeedsReview;
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
    }

    public async Task CheckAsync(LocalRepository repository, Guid taskId, CancellationToken token)
    {
        var task = await PendingAsync(taskId, token);
        if (task == null)
            return;
        if (task.LatestRequest?.Reaction == Reaction.VerifyRecovered)
            throw new InvalidOperationException("Recovered candidates require the recorded repository.");
        await VerifyAsync(repository, task, token);
    }

    private Task<WorkflowTask?> PendingAsync(Guid taskId, CancellationToken token)
        => db.Tasks.AsNoTracking().Include(t => t.Continuations.OrderByDescending(c => c.Number).Take(1))
            .SingleOrDefaultAsync(t => t.Id == taskId && t.Status == WorkflowStatus.AwaitingVerification, token);

    private async Task VerifyAsync(LocalRepository repository, WorkflowTask task, CancellationToken token)
    {
        var work = task.LatestRequest!;
        var request = new VerificationRequest(task.ProjectId, task.Id, work.AttemptId!.Value,
            work.VerificationVersionId!.Value, work.CandidateSha!, new(work.RequirementsVersion!, work.CheckerVersion!));
        if (request.Versions == CheckVersions.ProjectCommandsV1)
            request = request with { Commands = await PinnedCommandsAsync(request, token) };
        await verifier.VerifyAsync(repository, request, token);
    }

    // The commands of the version recorded at capture. A later edit does not change how this commit is judged.
    private async Task<CheckCommands> PinnedCommandsAsync(VerificationRequest request, CancellationToken token)
    {
        var pinned = await projects.GetVersionAsync(request.ProjectId, request.ConfigurationVersionId, token);
        var source = pinned?.Settings.Source
            ?? throw new InvalidOperationException("The captured settings have no project commands.");
        return new(source.Setup, source.Checks, TimeSpan.FromMinutes(source.CommandTimeoutMinutes));
    }
}
