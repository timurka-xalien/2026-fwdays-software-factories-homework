using Factory.Infrastructure.Messaging;

namespace Factory.Infrastructure.Persistence;

internal abstract class StoredEvent
{
    protected StoredEvent() { }

    protected StoredEvent(EventEnvelope envelope, string payload)
    {
        MessageId = envelope.MessageId;
        SourceModule = envelope.Contract.SourceModule;
        EventType = envelope.Contract.EventType;
        EventVersion = envelope.Contract.Version;
        ProjectId = envelope.Context.ProjectId;
        TaskId = envelope.Context.TaskId;
        AttemptId = envelope.Context.AttemptId;
        CorrelationId = envelope.Context.CorrelationId;
        CausationId = envelope.Context.CausationId;
        ConfigurationVersionId = envelope.Context.ConfigurationVersionId;
        OccurredAt = envelope.OccurredAt;
        Payload = payload;
    }

    public Guid MessageId { get; init; }
    public string EventType { get; init; } = null!;
    public int EventVersion { get; init; }
    public Guid ProjectId { get; init; }
    public Guid? TaskId { get; init; }
    public Guid? AttemptId { get; init; }
    public Guid CorrelationId { get; init; }
    public Guid? CausationId { get; init; }
    public Guid? ConfigurationVersionId { get; init; }
    public DateTimeOffset OccurredAt { get; init; }
    public string SourceModule { get; init; } = null!;
    public string Payload { get; init; } = null!;

    internal EventEnvelope ToEnvelope() => new(MessageId,
        new EventContract(SourceModule, EventType, EventVersion),
        new EventContext(ProjectId, CorrelationId, TaskId, AttemptId, CausationId, ConfigurationVersionId),
        OccurredAt);
}

internal sealed class EventLogEntry : StoredEvent
{
    private EventLogEntry() { }
    internal EventLogEntry(EventEnvelope envelope, string payload) : base(envelope, payload) { }
}

internal sealed class OutboxMessage : StoredEvent
{
    private OutboxMessage() { }
    internal OutboxMessage(EventEnvelope envelope, string payload) : base(envelope, payload) { }

    public DateTimeOffset? DispatchedAt { get; set; }
}
