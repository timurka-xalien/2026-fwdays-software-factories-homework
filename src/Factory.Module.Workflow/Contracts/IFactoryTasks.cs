namespace Factory.Module.Workflow.Contracts;

// A written task taken to a verified commit: the project's checks pass on the unchanged project, an agent does
// the work, the factory judges the exact commit, and a failure goes back to an agent until a limit is reached.
public interface IFactoryTasks
{
    // Code can inherit the public request of an approved Holdout task. Setup accepts optional notes.
    // The data directory holds clones, private drafts, logs and evidence.
    Task<Guid> CreateAsync(Guid projectId, TaskKind kind, string text, string dataDirectory,
        CancellationToken token = default, Guid? holdoutTaskId = null);

    Task<TaskDetails?> GetAsync(Guid taskId, CancellationToken token = default);

    Task<IReadOnlyList<TaskSummary>> ListAsync(CancellationToken token = default);

    // A comment goes to the next attempt. Rejecting a draft needs one.
    Task<AnswerResult> AnswerAsync(Guid taskId, Guid questionId, TaskAnswer answer, string? comment = null,
        CancellationToken token = default);

    // Stops the task and any agent working on it. False when the task is unknown, done or already cancelled.
    Task<bool> CancelAsync(Guid taskId, CancellationToken token = default);

    // Moves tasks on: one is worked on at a time, the oldest first. Slow steps run inside this call, and calling
    // it again after a restart repeats nothing.
    Task AdvanceAsync(CancellationToken token = default);
}

// Setup drafts project commands. Holdout drafts private checks for one public request.
public enum TaskKind { Code, Setup, Holdout }

// The columns of the board. The AI and human reviews come with later steps of the plan.
public enum TaskStage { ToDo, InProgress, Checks, AiReview, HumanReview, Done }

public enum TaskState { Active, WaitingForHuman, Cancelled }

// An Approval question takes Approve or Reject. A Failing one takes Retry, Reject or DropFailing, which saves only
// the commands that passed. Every other question takes Retry. Stop answers any of them.
public enum TaskAnswer { Retry, Stop, Approve, Reject, DropFailing }

// Why a task waits. Baseline: the checks fail before any work. Check: a commit could not be judged.
// Run: an attempt cannot start or was stopped. Project: the project's settings cannot be used.
// Approval: drafted commands all pass and wait for the owner. Failing: the project does not pass one of them.
// Setup: the agent found no command that could be a check.
public enum TaskQuestionKind { Baseline, AttemptLimit, Check, Run, Project, Approval, Setup, Failing }

public sealed record TaskSummary(Guid TaskId, Guid ProjectId, TaskKind Kind, string Title, TaskStage Stage,
    TaskState State, DateTimeOffset CreatedAt);

// Holdout has no candidate. On a completed Code task CommitSha is the verified commit.
public sealed record TaskDetails(Guid TaskId, Guid ProjectId, TaskKind Kind, string Text, TaskStage Stage,
    TaskState State, DateTimeOffset CreatedAt, string? BaseSha, string? BaselineEvidence, string? CommitSha,
    string? CandidateRepository, string Branch, TaskQuestionDetails? Question,
    IReadOnlyList<TaskAttemptDetails> Attempts, Guid? HoldoutTaskId = null, string? HoldoutVersion = null);

public sealed record TaskQuestionDetails(Guid QuestionId, TaskQuestionKind Kind, string Prompt);

// RunState is null until the attempt's agent run exists. CostUsd is the agent's own estimate.
public sealed record TaskAttemptDetails(Guid RunId, int Number, string? RunState, IReadOnlyList<string> Problems,
    string? CommitSha, string? Verdict, string? VerdictReason, string? EvidencePath, string? Model, decimal? CostUsd,
    long? InputTokens, long? OutputTokens, string? RunDirectory);
