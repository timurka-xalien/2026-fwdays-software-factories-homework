namespace Factory.Infrastructure.Persistence;

// Routes change through migrations. A delivery keeps its handler even if the route is later retired.
internal sealed class OutboxRoute
{
    public required string SourceModule { get; init; }
    public required string EventType { get; init; }
    public int EventVersion { get; init; }
    public required string HandlerId { get; init; }
}

internal sealed class OutboxDelivery
{
    public Guid MessageId { get; init; }
    public required string HandlerId { get; init; }
    public DateTimeOffset OccurredAt { get; init; }
    public DateTimeOffset? DeliveredAt { get; set; }
    public OutboxMessage Message { get; init; } = null!;
}
