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

// Only fixed, public instructions can cross into the writer's prompt.
public enum SyntheticRepair { Compilation = 1, ExactOutput }

public sealed record AttemptLaunch(MockBillingRoute Route, SyntheticRepair? Repair = null);

// The caller holds the attempt lock. A positive decision applies only to the immediate launch.
public interface IAttemptLaunchGate
{
    Task<AttemptLaunch?> AuthorizeAsync(RegisteredAttempt attempt, string? writerStartingSha, CancellationToken token);
}
