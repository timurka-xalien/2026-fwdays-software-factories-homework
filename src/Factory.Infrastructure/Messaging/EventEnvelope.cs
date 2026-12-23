namespace Factory.Infrastructure.Messaging;

public sealed record EventContract(string SourceModule, string EventType, int Version);

public interface IIntegrationEvent
{
    static abstract EventContract Contract { get; }
}

public sealed record EventContext(
    Guid ProjectId,
    Guid CorrelationId,
    Guid? TaskId = null,
    Guid? AttemptId = null,
    Guid? CausationId = null,
    Guid? ConfigurationVersionId = null);

public sealed record EventEnvelope(
    Guid MessageId,
    EventContract Contract,
    EventContext Context,
    DateTimeOffset OccurredAt)
{
    internal static EventEnvelope Create(EventContract contract, EventContext context)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contract.SourceModule);
        ArgumentException.ThrowIfNullOrWhiteSpace(contract.EventType);
        ArgumentOutOfRangeException.ThrowIfLessThan(contract.Version, 1);
        if (context.ProjectId == Guid.Empty || context.CorrelationId == Guid.Empty)
            throw new ArgumentException("Project and correlation IDs are required.", nameof(context));
        if (context.AttemptId.HasValue && !context.TaskId.HasValue)
            throw new ArgumentException("An attempt requires a task ID.", nameof(context));

        return new EventEnvelope(Guid.CreateVersion7(), contract, context, DateTimeOffset.UtcNow);
    }
}
