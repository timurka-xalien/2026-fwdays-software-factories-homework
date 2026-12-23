namespace Factory.Infrastructure.Persistence;

internal sealed class InboxReceipt
{
    public required Guid MessageId { get; init; }
    public required string HandlerId { get; init; }
    public Guid? TaskId { get; init; }
    public Guid? AttemptId { get; init; }
    public required DateTimeOffset ProcessedAt { get; init; }
}
