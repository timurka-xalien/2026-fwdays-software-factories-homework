using Factory.Infrastructure.Messaging;

namespace Factory.Module.Execution.Contracts;

// One written task given to a coding agent in its own clone. The factory, not the agent, decides what came of it.
public interface IAgentRuns
{
    // Why agents started by this process would end with it, or null when they outlive it, as they should.
    string? RestartWarning { get; }

    // Clones the repository, runs the setup command and starts the agent. Returns once the agent is running
    // or the run has already ended. A repeated RunId starts nothing.
    Task<AgentRunReport> StartAsync(AgentRunRequest request, CancellationToken token = default);

    // Follows a run until it ends, enforcing the time limit and stop requests. Safe after a controller restart
    // and next to another follower.
    Task<AgentRunReport> FollowAsync(Guid runId, Action<string>? activity = null, CancellationToken token = default);

    // Records the request, which the follower carries out. False when the run is unknown or has ended.
    Task<bool> RequestStopAsync(Guid runId, CancellationToken token = default);

    Task<AgentRunReport?> GetAsync(Guid runId, CancellationToken token = default);

    Task<IReadOnlyList<Guid>> ListActiveAsync(CancellationToken token = default);
}

// Setup runs in the clone before the agent starts and is bounded by CommandTimeout. TimeLimit bounds the agent.
// Runs with the same TaskId share one clone: a later run continues where the earlier one stopped, without
// cloning or setup. Its work must then build on Since and go beyond it.
public sealed record AgentRunRequest(Guid RunId, Guid ProjectId, Guid ConfigurationVersionId, string Agent,
    string? Model, AgentBilling Billing, TimeSpan TimeLimit, string Repository, string Base, string? Setup,
    TimeSpan CommandTimeout, string Task, string DataDirectory, Guid? TaskId = null, string? Since = null,
    bool ReplyOnly = false);

// A task's run has ended, whatever the outcome. The report holds the details.
public sealed record AgentRunEnded(Guid RunId) : IIntegrationEvent
{
    public static EventContract Contract { get; } = new("Execution", "AgentRunEnded", 1);
}

public enum AgentBilling { Subscription, ApiKey }

// Unfinished: the agent ended well but left no new commit or left work uncommitted.
// Lost: the controller stopped before the agent was recorded as running.
public enum AgentRunState { Preparing, Running, Collecting, Finished, Unfinished, Failed, TimedOut, Stopped, Lost }

// CostUsd is the agent's own estimate, not a bill. Extensions are the plugins and tool servers it loaded.
public sealed record AgentRunReport(Guid RunId, AgentRunState State, string Agent, string? Model,
    string? StartingSha, string? CommitSha, IReadOnlyList<string> Problems, decimal? CostUsd, long? InputTokens,
    long? OutputTokens, int? Turns, int? ExitCode, string? Message, IReadOnlyList<string> Extensions,
    string RunDirectory, string CandidateRepository);

// Where the controller's own installation of each agent is, when not in its usual place. Never from a project.
public sealed record AgentExecutables(string? ClaudeCode = null);
