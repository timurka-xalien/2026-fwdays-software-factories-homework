using Factory.Infrastructure.Local;

namespace Factory.Module.Workflow.Contracts;

// Explicit entry points for the controlled synthetic repository. No automatic execution on arbitrary projects.
public interface ICandidateReview
{
    Task<string> CaptureAsync(LocalRepository repository, Guid taskId, Guid attemptId,
        CancellationToken token = default);
    Task CheckRecoveredAsync(CancellationToken token = default);
    Task CheckAsync(LocalRepository repository, Guid taskId, CancellationToken token = default);
}
