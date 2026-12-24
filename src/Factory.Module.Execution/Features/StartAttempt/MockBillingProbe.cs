using Factory.Module.Execution.Contracts;

namespace Factory.Module.Execution.Features.StartAttempt;

// Fixed accounts for the two offline test subscriptions. No provider or host credentials.
internal sealed class MockBillingProbe : IMockBillingProbe
{
    public Task<MockBillingEvidence?> ReadAsync(MockSubscription subscription, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult<MockBillingEvidence?>(subscription is MockSubscription.Primary or MockSubscription.Secondary
            ? new(subscription, MockLogin.Subscription, SubscriptionConfigured: true, ApiKeyConfigured: false)
            : null);
    }
}
