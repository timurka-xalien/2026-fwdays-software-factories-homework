namespace Factory.Module.Workflow.Contracts;

public interface ITaskWorkflow
{
    Task<TaskCheckpoint> StartPausedAsync(Guid projectId, CancellationToken cancellationToken = default);

    Task<TaskCheckpoint?> GetAsync(Guid taskId, CancellationToken cancellationToken = default);

    Task<AnswerResult> AnswerAsync(Guid taskId, Guid questionId, HumanAnswer answer,
        CancellationToken cancellationToken = default);
}

public enum HumanAnswer { Continue = 1, Cancel = 2 }
public enum WorkflowStatus { WaitingForHuman, Ready, Cancelled }
public enum AnswerResult { Applied, AlreadyResolved, QuestionNotFound, ProjectInactive }

public sealed record TaskCheckpoint(
    Guid TaskId, Guid ProjectId, Guid StartVersionId, DateTimeOffset StartedAt,
    Guid QuestionId, string Question, HumanDecision? Decision)
{
    public WorkflowStatus Status => Decision?.Answer switch
    {
        null => WorkflowStatus.WaitingForHuman,
        HumanAnswer.Continue => WorkflowStatus.Ready,
        HumanAnswer.Cancel => WorkflowStatus.Cancelled,
        _ => throw new InvalidOperationException("Unknown checkpoint answer.")
    };
}

public sealed record HumanDecision(HumanAnswer Answer, Guid ConfigurationVersionId, DateTimeOffset AnsweredAt);
