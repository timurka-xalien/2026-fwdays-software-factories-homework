using Factory.Module.Execution.Contracts;

namespace Factory.Module.Workflow.Persistence;

internal enum AuthorizationStage { Registration, Launch }

internal enum AuthorizationResult
{
    Unknown, Subscription, ApiKey, WrongSubscription, ConflictingCredentials, LoginMismatch, MissingCredentials,
    ProjectInactive, AttemptLimit, UnsupportedBilling, SubscriptionRevoked, VerificationMismatch,

    // Keep historical Step 9c audit rows and paused continuations readable. Never issue these results.
    IncludedOnly, PaidCredits, PaidOverage, AutomaticPurchases
}

internal sealed class AuthorizationCheck
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid RequestId { get; init; }
    public Guid? AttemptId { get; init; }
    public Guid? ConfigurationVersionId { get; init; }
    public MockSubscription Subscription { get; init; }
    public AuthorizationStage Stage { get; init; }
    public AuthorizationResult Result { get; init; }
    public DateTimeOffset CheckedAt { get; private set; }
}
