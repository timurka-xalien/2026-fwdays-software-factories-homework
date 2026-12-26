using Factory.Module.Execution.Contracts;
using Factory.Module.Verification.Contracts;
using Factory.Module.Workflow.Contracts;

namespace Factory.Module.Workflow.Persistence;

// A written task and its history. Kept apart from the rehearsal's WorkflowTask, which the real loop replaces.
internal sealed class FactoryTask
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required Guid ProjectId { get; init; }
    public required Guid CreatedVersionId { get; init; }
    public required TaskKind Kind { get; init; }
    public required string Text { get; init; }
    public required string DataDirectory { get; init; }
    public DateTimeOffset CreatedAt { get; private set; }
    public TaskStage Stage { get; set; } = TaskStage.ToDo;
    public TaskState State { get; set; } = TaskState.Active;
    // The commit the project's checks passed on before any agent worked. Every attempt builds on it.
    public string? BaseSha { get; set; }
    public string? BaselineEvidence { get; set; }
    // Attempts a person allowed beyond the project's limit.
    public int GrantedAttempts { get; set; }
    // Setup stores the proposed commands. Holdout stores only the digest of the proposed file.
    public string? Draft { get; set; }
    // The approved draft and the digest of its private file, fixed when the coding task is created.
    public Guid? HoldoutTaskId { get; init; }
    public string? HoldoutVersion { get; init; }
    public List<TaskAttempt> Attempts { get; } = [];
    public List<TaskQuestion> Questions { get; } = [];

    public TaskAttempt? LatestAttempt => Attempts.MaxBy(a => a.Number);
    public TaskQuestion? OpenQuestion => State == TaskState.WaitingForHuman ? Questions.MaxBy(q => q.Sequence) : null;

    public void Ask(TaskQuestionKind kind, string prompt)
    {
        Questions.Add(new TaskQuestion { Kind = kind, Prompt = prompt, Sequence = Questions.Count });
        State = TaskState.WaitingForHuman;
    }

    // The work must go beyond the given commit. A failed check travels with the attempts until a new verdict.
    public void NextAttempt(string sinceSha, string? checkFailure)
    {
        Attempts.Add(new TaskAttempt
        {
            Number = (LatestAttempt?.Number ?? 0) + 1, SinceSha = sinceSha, CheckFailure = checkFailure
        });
        Stage = TaskStage.InProgress;
    }
}

// One agent run and the judgement of what it left. Its ID is the run's ID.
internal sealed class TaskAttempt
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid TaskId { get; init; }
    public required int Number { get; init; }
    public required string SinceSha { get; init; }
    public string? CheckFailure { get; init; }
    // The settings the agent was launched with.
    public Guid? ConfigurationVersionId { get; set; }
    // How the run ended. Null until then.
    public AgentRunState? RunState { get; set; }
    public string[] Problems { get; set; } = [];
    public string? CommitSha { get; set; }
    // Names one judgement of the commit. A repeated judgement gets a new one.
    public Guid CheckId { get; set; } = Guid.CreateVersion7();
    public Guid? VerificationVersionId { get; set; }
    public string? RequirementsVersion { get; set; }
    public string? CheckerVersion { get; set; }
    public Verdict? Verdict { get; set; }
    public string? VerdictReason { get; set; }
    // A setup draft has no verification report, only this evidence file.
    public string? CheckEvidence { get; set; }
}

internal sealed class TaskQuestion
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid TaskId { get; init; }
    public required int Sequence { get; init; }
    public required TaskQuestionKind Kind { get; init; }
    public required string Prompt { get; init; }
    public TaskAnswer? Answer { get; set; }
    public string? Comment { get; set; }
    public Guid? AnswerVersionId { get; set; }
    public DateTimeOffset? AnsweredAt { get; set; }
}
