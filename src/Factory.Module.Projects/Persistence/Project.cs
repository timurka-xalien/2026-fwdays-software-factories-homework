using Factory.Module.Projects.Contracts;

namespace Factory.Module.Projects.Persistence;

internal sealed class Project
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required string Name { get; init; }
    public DateTimeOffset? ArchivedAt { get; set; }
}

internal sealed class ConfigurationVersion
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required Guid ProjectId { get; init; }
    public required int Revision { get; init; }
    public DateTimeOffset RecordedAt { get; private set; }
    public required int AttemptLimit { get; init; }
    public required BillingMode Billing { get; init; }
    public required QuotaPolicy OnQuotaExhaustion { get; init; }
    public required bool AllowSecondaryMockSubscription { get; init; }
    public required VerificationProfile Verification { get; init; }
    public ProjectSource? Source { get; init; }
    public AgentSettings? Agent { get; init; }

    public ProjectConfiguration ToContract() => new(ProjectId, Id, Revision, RecordedAt,
        new ProjectSettings(AttemptLimit, Billing, OnQuotaExhaustion, AllowSecondaryMockSubscription, Verification,
            Source, Agent));
}
