namespace Factory.Infrastructure.Persistence;

internal abstract class StoredEvent
{
    public required Guid MessageId { get; init; }
    public required string EventType { get; init; }
    public required int EventVersion { get; init; }
    public required Guid ProjectId { get; init; }
    public Guid? TaskId { get; init; }
    public Guid? AttemptId { get; init; }
    public required Guid CorrelationId { get; init; }
    public Guid? CausationId { get; init; }
    public Guid? ConfigurationVersionId { get; init; }
    public required DateTimeOffset OccurredAt { get; init; }
    public required string SourceModule { get; init; }
    public required string Payload { get; init; }
}

internal sealed class EventLogEntry : StoredEvent;

internal sealed class OutboxMessage : StoredEvent
{
    public DateTimeOffset? DispatchedAt { get; set; }
}
