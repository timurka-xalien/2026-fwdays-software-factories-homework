namespace Factory.Module.Execution.Contracts;

// Synthetic account observations only. Never accept keys, account names or provider transcripts here.
public interface IMockBillingProbe
{
    Task<MockBillingEvidence?> ReadAsync(MockSubscription subscription, CancellationToken token);
}

public enum MockLogin { Unknown, Subscription, ApiKey, Other }

public sealed record MockBillingEvidence(
    MockSubscription Subscription, MockLogin Login, bool? SubscriptionConfigured, bool? ApiKeyConfigured);

public enum MockBillingRoute { Subscription = 1, ApiKey }

// The caller holds the attempt lock. A positive decision applies only to the immediate launch.
public interface IAttemptLaunchGate
{
    Task<MockBillingRoute?> AuthorizeAsync(RegisteredAttempt attempt, CancellationToken token);
}
