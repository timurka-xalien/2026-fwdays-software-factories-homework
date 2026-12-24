using Factory.Module.Execution.Contracts;
using Factory.Module.Projects.Contracts;
using Factory.Module.Verification.Contracts;
using Factory.Module.Workflow.Contracts;
using Factory.Module.Workflow.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Factory.Module.Workflow.Features;

internal sealed class AttemptLaunchGate(WorkflowDbContext db, ProviderAuthorization authorization,
    ICandidateVerifier verifier) : IAttemptLaunchGate
{
    public async Task<AttemptLaunch?> AuthorizeAsync(RegisteredAttempt attempt, string? writerStartingSha,
        CancellationToken token)
    {
        var request = attempt.Request;
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var task = await db.LockAsync(request.TaskId, token);
        if (task?.LatestRequest is not { } work || task.ProjectId != request.ProjectId ||
            work.RequestId != request.RequestId || work.Number != request.Number ||
            work.Subscription != request.Subscription || work.Reaction != null)
            return null;

        // A committed registration may be visible before Workflow has recovered its acknowledgement.
        var acknowledged = task.Status == WorkflowStatus.AwaitingOutcome && work.AttemptId == attempt.AttemptId &&
            work.DispatchVersionId == request.ConfigurationVersionId;
        if (!acknowledged && !(task.Status == WorkflowStatus.Ready && work.AttemptId == null))
            return null;

        var route = await authorization.CheckLaunchAsync(task, work, attempt.AttemptId,
            writerStartingSha == null ? null : VerificationProfile.TwoFileDotnetV1, token);
        AttemptLaunch? launch = route is null ? null : new(route.Value);
        if (launch != null && writerStartingSha != null &&
            task.Continuations.SingleOrDefault(c => c.Number == work.Number - 1) is { CandidateSha: not null } previous)
        {
            if (previous.CandidateSha != writerStartingSha)
            {
                task.Ask(QuestionKind.Recovery,
                    "The task branch moved since verification. Inspect the new commit. Stop this task?", previous.Number);
                launch = null;
            }
            else if (await ReadRepairAsync(task, previous, token) is { } repair)
                launch = new(launch.Route, repair);
            else
            {
                task.Ask(QuestionKind.Recovery,
                    "The previous failure could not be confirmed. Inspect the verification evidence. Stop this task?", previous.Number);
                launch = null;
            }
        }

        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return launch;
    }

    private async Task<SyntheticRepair?> ReadRepairAsync(WorkflowTask task, Continuation previous, CancellationToken token)
    {
        if (previous.AttemptId is not Guid id || previous.VerdictVersionId == null)
            return null;
        var report = await verifier.FindAsync(id, token);
        if (report is not { Verdict: Verdict.Failed } || !previous.WasCheckedWith(CheckVersions.TwoFileDotnetV1) ||
            report.ProjectId != task.ProjectId || report.TaskId != task.Id || report.AttemptId != id ||
            report.CandidateSha != previous.CandidateSha || report.ConfigurationVersionId != previous.VerificationVersionId ||
            report.RequirementsVersion != previous.RequirementsVersion || report.CheckerVersion != previous.CheckerVersion ||
            !await verifier.EvidenceIntactAsync(report, token))
            return null;

        // The reason may contain arbitrary text. Only choose instructions defined for this checker version.
        return report.Reason switch
        {
            "OutputMismatch" => SyntheticRepair.ExactOutput,
            "CompilationFailed" => SyntheticRepair.Compilation,
            _ => null
        };
    }
}
