using Factory.Infrastructure.Messaging;
using Factory.Module.Projects.Contracts;
using Factory.Module.Verification.Contracts;
using Factory.Module.Workflow.Contracts;
using Factory.Module.Workflow.Persistence;

namespace Factory.Module.Workflow.Features;

internal sealed class CandidateCheckedHandler(IProjectRegistry projects, ICandidateVerifier verifier)
    : IEventHandler<CandidateChecked, WorkflowDbContext>
{
    public async Task HandleAsync(WorkflowDbContext db, CandidateChecked message, EventEnvelope envelope,
        CancellationToken cancellationToken)
    {
        var context = envelope.Context;
        if (context.TaskId is not Guid taskId || context.AttemptId is not Guid attemptId)
            throw new InvalidOperationException("Missing verification identity.");
        var task = await db.LockAsync(taskId, cancellationToken);
        if (task?.Status != WorkflowStatus.AwaitingVerification || task.LatestRequest?.AttemptId != attemptId)
            return;

        var work = task.LatestRequest;
        var report = await verifier.FindAsync(attemptId, cancellationToken);
        if (report is null || task.ProjectId != context.ProjectId || report.ProjectId != task.ProjectId ||
            report.TaskId != taskId || report.ConfigurationVersionId != context.ConfigurationVersionId ||
            work.VerificationVersionId != context.ConfigurationVersionId || work.CandidateSha != message.CandidateSha ||
            work.RequirementsVersion != message.RequirementsVersion || work.CheckerVersion != message.CheckerVersion ||
            report.CandidateSha != message.CandidateSha || report.RequirementsVersion != message.RequirementsVersion ||
            report.CheckerVersion != message.CheckerVersion || report.Verdict != message.Verdict)
            throw new InvalidOperationException("Verdict does not match the recorded candidate and report.");

        var current = await projects.GetCurrentAsync(task.ProjectId, cancellationToken);
        work.VerdictVersionId = current?.VersionId;
        if (current is null)
            task.Status = WorkflowStatus.Blocked;
        else if (report.Verdict == Verdict.Inconclusive || !await verifier.EvidenceIntactAsync(report, cancellationToken))
            task.Status = WorkflowStatus.NeedsReview;
        else if (report.Verdict == Verdict.Failed)
            task.Schedule(work.Subscription);
        else if (report.Verdict == Verdict.Passed)
            task.Status = WorkflowStatus.Verified;
        else
            throw new InvalidOperationException("Unknown verification verdict.");
    }
}
