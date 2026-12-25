using Factory.Module.Execution.Contracts;
using Factory.Module.Projects.Contracts;
using Factory.Module.Verification.Contracts;
using Factory.Module.Workflow.Contracts;

namespace Factory.Module.Workflow.Persistence;

internal sealed class WorkflowTask
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required Guid ProjectId { get; init; }
    public required Guid StartVersionId { get; init; }
    public DateTimeOffset StartedAt { get; private set; }
    public WorkflowStatus Status { get; set; } = WorkflowStatus.WaitingForHuman;
    public List<Question> Questions { get; } = [];
    public List<Continuation> Continuations { get; } = [];

    public Question LatestQuestion => Questions.MaxBy(q => q.Sequence)!;
    public Continuation? LatestRequest => Continuations.MaxBy(c => c.Number);

    public void CaptureCandidate(string sha, ProjectConfiguration current)
    {
        var work = LatestRequest ?? throw new InvalidOperationException("Missing candidate attempt.");
        if (work.CandidateSha != null)
            throw new InvalidOperationException("Candidate already captured.");
        if (current.ProjectId != ProjectId)
            throw new InvalidOperationException("Configuration belongs to another project.");
        var versions = current.Settings.Verification switch
        {
            VerificationProfile.TwoFileDotnetV1 => CheckVersions.TwoFileDotnetV1,
            VerificationProfile.Kbd01PublicV1 => CheckVersions.Kbd01PublicV1,
            VerificationProfile.ProjectCommandsV1 => CheckVersions.ProjectCommandsV1,
            _ => throw new InvalidOperationException("Unknown verification profile.")
        };
        work.CandidateSha = sha;
        work.VerificationVersionId = current.VersionId;
        work.RequirementsVersion = versions.RequirementsVersion;
        work.CheckerVersion = versions.CheckerVersion;
        Status = WorkflowStatus.AwaitingVerification;
    }

    public void Ask(QuestionKind kind, string prompt, int afterAttempt, Guid? questionId = null)
    {
        Questions.Add(new Question
        {
            Id = questionId ?? Guid.CreateVersion7(),
            Kind = kind, Prompt = prompt, AfterAttempt = afterAttempt,
            Sequence = Questions.Count
        });
        Status = WorkflowStatus.WaitingForHuman;
    }

    public void Schedule(MockSubscription subscription, Guid? questionId = null)
    {
        Continuations.Add(new Continuation
        {
            RequestId = questionId ?? Guid.CreateVersion7(),
            Number = (LatestRequest?.Number ?? 0) + 1,
            Subscription = subscription
        });
        Status = WorkflowStatus.Ready;
    }
}

internal sealed class Question
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid TaskId { get; init; }
    public required QuestionKind Kind { get; init; }
    public int Sequence { get; init; }
    public int AfterAttempt { get; init; }
    public required string Prompt { get; init; }
    public Decision? Decision { get; set; }
}

internal sealed class Decision
{
    public Guid QuestionId { get; init; }
    public required HumanAnswer Answer { get; init; }
    public required Guid ConfigurationVersionId { get; init; }
    public DateTimeOffset AnsweredAt { get; private set; }
}

internal enum Reaction
{
    AskHuman, WaitForReset, SwitchProvider, Stop, Retry, MockCompleted, ProjectInactive,
    ReviewInterruption, VerifyRecovered, ReviewCandidate
}

internal sealed class Continuation
{
    public required Guid RequestId { get; init; }
    public Guid TaskId { get; init; }
    public required int Number { get; init; }
    public required MockSubscription Subscription { get; init; }
    public Guid? AttemptId { get; set; }
    public Guid? DispatchVersionId { get; set; }
    public AuthorizationResult? DeniedBecause { get; set; }
    public Reaction? Reaction { get; set; }
    public Guid? ReactionVersionId { get; set; }
    public Guid? ResetVersionId { get; set; }
    public string? CandidateSha { get; set; }
    public Guid? VerificationVersionId { get; set; }
    public string? RequirementsVersion { get; set; }
    public string? CheckerVersion { get; set; }
    public Guid? VerdictVersionId { get; set; }

    public bool WasCheckedWith(CheckVersions versions) =>
        RequirementsVersion == versions.RequirementsVersion && CheckerVersion == versions.CheckerVersion;
}
