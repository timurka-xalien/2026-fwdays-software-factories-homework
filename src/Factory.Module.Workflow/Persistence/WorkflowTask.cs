using Factory.Module.Workflow.Contracts;

namespace Factory.Module.Workflow.Persistence;

// The initial slice has one checkpoint at task start.
internal sealed class WorkflowTask
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required Guid ProjectId { get; init; }
    public required Guid StartVersionId { get; init; }
    public DateTimeOffset StartedAt { get; private set; }
    public Guid QuestionId { get; init; } = Guid.CreateVersion7();
    public required string Question { get; init; }
    public Decision? Decision { get; private set; }

    public TaskCheckpoint ToContract() => new(Id, ProjectId, StartVersionId, StartedAt, QuestionId, Question,
        Decision is null ? null : new HumanDecision(Decision.Answer, Decision.ConfigurationVersionId, Decision.AnsweredAt));
}

internal sealed class Decision
{
    public required Guid QuestionId { get; init; }
    public required HumanAnswer Answer { get; init; }
    public required Guid ConfigurationVersionId { get; init; }
    public DateTimeOffset AnsweredAt { get; private set; }
}

internal sealed class Continuation
{
    public required Guid QuestionId { get; init; }
}
