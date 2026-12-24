using Factory.Infrastructure.Messaging;

namespace Factory.Module.Execution.Contracts;

public interface IAttemptRegistry
{
    Task<RegisteredAttempt?> FindAsync(Guid requestId, CancellationToken token);
    Task<RegisteredAttempt> RegisterAsync(AttemptRequest request, CancellationToken token);
}

public interface IMockAttemptProcessor
{
    Task RunPendingAsync(CancellationToken token);
}

public enum MockSubscription { Primary = 1, Secondary = 2 }
public enum AttemptOutcome { QuotaExhausted = 1, Completed = 2, Failed = 3, Interrupted = 4 }

public sealed record AttemptRequest(Guid RequestId, Guid ProjectId, Guid TaskId, int Number,
    MockSubscription Subscription, Guid ConfigurationVersionId);

public sealed record RegisteredAttempt(Guid AttemptId, AttemptRequest Request);

// Older completions were simulations or inspections. Writers must supply separate Git evidence.
public sealed record AttemptReported(AttemptOutcome Outcome, bool ExpectsCandidate = false) : IIntegrationEvent
{
    public static EventContract Contract { get; } = new("Execution", "AttemptReported", 1);
}

// Step 7 runners are pure simulations. A real process needs a separate launch and recovery boundary.
public interface IAgentRunner
{
    AttemptOutcome Run(RegisteredAttempt attempt, MockBillingRoute route);
}
