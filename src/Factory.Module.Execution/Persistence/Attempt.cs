using Factory.Module.Execution.Contracts;

namespace Factory.Module.Execution.Persistence;

internal sealed class Attempt
{
    public Guid Id { get; init; }
    public Guid RequestId { get; init; }
    public Guid ProjectId { get; init; }
    public Guid TaskId { get; init; }
    public int Number { get; init; }
    public MockSubscription Subscription { get; init; }
    public Guid ConfigurationVersionId { get; init; }
    public DateTimeOffset RegisteredAt { get; private set; }
    public AttemptOutcome? Outcome { get; set; }

    public RegisteredAttempt ToContract() => new(Id,
        new AttemptRequest(RequestId, ProjectId, TaskId, Number, Subscription, ConfigurationVersionId));
}
