using Factory.Module.Execution.Contracts;

namespace Factory.Module.Execution.Persistence;

// One agent given one task. Its raw output stays on disk, in the run's folder.
internal sealed class AgentRun
{
    public required Guid Id { get; init; }
    public required Guid ProjectId { get; init; }
    public required Guid ConfigurationVersionId { get; init; }
    public required string Agent { get; init; }
    public required AgentBilling Billing { get; init; }
    public required TimeSpan TimeLimit { get; init; }
    public required string Task { get; init; }
    public required string Repository { get; init; }
    public required string Base { get; init; }
    public required string DataDirectory { get; init; }
    public Guid? TaskId { get; init; }
    public bool ReplyOnly { get; init; }
    public AgentRunState State { get; set; } = AgentRunState.Preparing;
    public string? Model { get; set; }
    public string? StartingSha { get; set; }
    // What setup had already changed, which is not the agent's leftover.
    public string[] Baseline { get; set; } = [];
    public DateTimeOffset? Deadline { get; set; }
    public int? Pid { get; set; }
    public long? ProcessStarted { get; set; }
    public string? ProcessScope { get; set; }
    public DateTimeOffset? StopRequestedAt { get; set; }
    public AgentEnding? Ending { get; set; }
    public long OutputOffset { get; set; }
    public string? SessionId { get; set; }
    public string[] Extensions { get; set; } = [];
    public bool? Succeeded { get; set; }
    public string? Message { get; set; }
    public decimal? CostUsd { get; set; }
    public long? InputTokens { get; set; }
    public long? OutputTokens { get; set; }
    public int? Turns { get; set; }
    public int? ExitCode { get; set; }
    public string? CommitSha { get; set; }
    public string[] Problems { get; set; } = [];

    public string Directory => Path.Combine(DataDirectory, "runs", Id.ToString("N"));
    // A task keeps one clone for all its runs. Each run keeps its own output.
    public string? TaskDirectory => TaskId is { } task ? Path.Combine(DataDirectory, "tasks", task.ToString("N")) : null;
    public string WorkDirectory => Path.Combine(TaskDirectory ?? Directory, "work");
    public string Branch => $"factory/{TaskId ?? Id:N}";
    // Results live apart from the source repository, so a later clone does not receive them.
    public string CandidateRepository => Path.Combine(DataDirectory, "projects", ProjectId.ToString("N"), "candidates.git");

    public bool Ended => State is not (AgentRunState.Preparing or AgentRunState.Running or AgentRunState.Collecting);
}

// Why the agent's process is no longer running.
internal enum AgentEnding { Exited, Stopped, TimedOut }
