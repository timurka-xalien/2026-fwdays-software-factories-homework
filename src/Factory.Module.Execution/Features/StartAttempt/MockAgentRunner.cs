using Factory.Module.Execution.Contracts;

namespace Factory.Module.Execution.Features.StartAttempt;

internal sealed class MockAgentRunner : IAgentRunner
{
    public AttemptOutcome Run(RegisteredAttempt attempt, MockBillingRoute route) =>
        route == MockBillingRoute.Subscription && attempt.Request.Number == 1
            ? AttemptOutcome.QuotaExhausted : AttemptOutcome.Completed;
}
