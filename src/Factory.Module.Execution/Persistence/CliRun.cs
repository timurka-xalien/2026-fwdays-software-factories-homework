namespace Factory.Module.Execution.Persistence;

// Only the controlled Claude stand-in uses this table. Raw output stays on disk.
internal sealed class CliRun
{
    public Guid AttemptId { get; init; }
    public required string RepositoryRoot { get; init; }
    public required string StartingSha { get; init; }
    public DateTimeOffset Deadline { get; init; }
    public int? Pid { get; set; }
    public long? CreationFileTime { get; set; }
    public string? ImagePath { get; set; }
    public int? ToolPid { get; set; }
    public long? ToolCreationFileTime { get; set; }
    public long ByteOffset { get; set; }
    public int Records { get; set; }
    public bool SawSuccess { get; set; }
    public bool CaptureGap { get; set; }
    public int? ExitCode { get; set; }
    public CliState State { get; set; } = CliState.Starting;
    public Reconciliation? Recovery { get; set; }
    public string? RecoveredSha { get; set; }
    public PublicationState? Publication { get; set; }
    public string? RemoteStartingSha { get; init; }
    public string? RemoteObservedSha { get; set; }
    public DraftState? Draft { get; set; }
    public int? StartingDraftNumber { get; init; }
    public int? DraftNumber { get; set; }
    public string DirectoryPath => Path.Combine(RepositoryRoot, "attempts", AttemptId.ToString("N"));
}

internal enum DraftState { Pending, AtCandidate, Unconfirmed, Unchanged, Conflict, Unknown }

// Null publication means this attempt had no remote access.
internal enum PublicationState { Pending, AtCandidate, Unconfirmed, Unchanged, Unexpected, Unknown }

// Null identifies the original read-only rehearsal, including pre-upgrade rows.
internal enum Reconciliation { Pending, Uncertain, NoCommit, Candidate, ToolPending }

internal enum CliState
{
    Starting, Running, Completed, InvalidOutput, NonzeroExit, TimedOut, IdentityUncertain,
    ExitUnknown, WorkspaceChanged, LaunchFailed, WaitingForTool, ToolExited, ToolTimedOut, ToolUncertain
}
