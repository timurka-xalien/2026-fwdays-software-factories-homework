namespace Factory.Module.Workflow.Contracts;

public interface ITaskWorkflow
{
    Task<TaskCheckpoint> StartPausedAsync(Guid projectId, CancellationToken cancellationToken = default);

    Task<TaskCheckpoint?> GetAsync(Guid taskId, CancellationToken cancellationToken = default);

    Task<AnswerResult> AnswerAsync(Guid taskId, Guid questionId, HumanAnswer answer,
        CancellationToken cancellationToken = default);

    Task<bool> ConfirmMockResetAsync(Guid taskId, Guid exhaustedAttemptId,
        CancellationToken cancellationToken = default);
}

public enum HumanAnswer { Continue = 1, Cancel, WaitForReset, SwitchProvider, Stop, Recheck }
public enum WorkflowStatus
{
    WaitingForHuman, Ready, Cancelled, AwaitingOutcome, WaitingForReset, Stopped, Blocked, MockCompleted,
    AwaitingVerification, Verified, NeedsReview
}
public enum AnswerResult { Applied, AlreadyResolved, QuestionNotFound, ProjectInactive, AnswerNotAllowed }
public enum QuestionKind { Start, Quota, Recovery, Authorization, Configuration }

public sealed record TaskCheckpoint(
    Guid TaskId, Guid ProjectId, Guid StartVersionId, DateTimeOffset StartedAt,
    Guid QuestionId, string Question, HumanDecision? Decision, WorkflowStatus Status,
    QuestionKind Kind, Guid? LastAttemptId, bool CanSwitchProvider, string? CandidateSha,
    string? RequirementsVersion, string? CheckerVersion);

public sealed record HumanDecision(HumanAnswer Answer, Guid ConfigurationVersionId, DateTimeOffset AnsweredAt);
