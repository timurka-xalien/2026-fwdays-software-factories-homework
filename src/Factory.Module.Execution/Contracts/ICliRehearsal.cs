using Factory.Infrastructure.Local;

namespace Factory.Module.Execution.Contracts;

// Explicit calls for the Windows and Linux test fixtures. No command, credentials or provider executable from project input.
public interface ICliRehearsal
{
    Task RunAsync(Guid attemptId, LocalRepository repository, DateTimeOffset deadline, CancellationToken token);
    Task RunCandidateAsync(Guid attemptId, LocalRepository repository, DateTimeOffset deadline, CancellationToken token);
    Task RunToolAsync(Guid attemptId, LocalRepository repository, DateTimeOffset deadline, CancellationToken token);
    Task RunPushAsync(Guid attemptId, LocalRepository repository, DateTimeOffset deadline, CancellationToken token);
    Task RunDraftAsync(Guid attemptId, LocalRepository repository, DateTimeOffset deadline, CancellationToken token);
    Task<ReconciledAttempt?> FindReconciledAsync(Guid taskId, Guid attemptId, CancellationToken token);
    Task RecoverPendingAsync(CancellationToken token);
}

// Null result means unresolved ownership. A reconciled attempt with no SHA left no new commit.
public sealed record ReconciledAttempt(string RepositoryRoot, string? CandidateSha, bool LocalWriter);
