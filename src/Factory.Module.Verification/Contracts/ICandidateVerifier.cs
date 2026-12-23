using Factory.Infrastructure.Local;
using Factory.Infrastructure.Messaging;

namespace Factory.Module.Verification.Contracts;

public interface ISyntheticCheck
{
    Task<CheckResult> RunAsync(string sourceDirectory, CancellationToken token = default);
}

public sealed record CheckResult(Verdict Verdict, string Reason, CommandResult? Build = null, CommandResult? Run = null);

public interface ICandidateVerifier
{
    Task<VerificationReport> VerifyAsync(LocalRepository repository, VerificationRequest request,
        CancellationToken token = default);
    Task<VerificationReport?> FindAsync(Guid attemptId, CancellationToken token = default);
    Task<bool> EvidenceIntactAsync(VerificationReport report, CancellationToken token = default);
}

public sealed record VerificationRequest(Guid ProjectId, Guid TaskId, Guid AttemptId,
    Guid ConfigurationVersionId, string CandidateSha);

public enum Verdict { Passed = 1, Failed, Inconclusive }

public sealed record VerificationReport(Guid AttemptId, Guid ProjectId, Guid TaskId, Guid ConfigurationVersionId,
    string CandidateSha, string RequirementsVersion, string CheckerVersion, Verdict Verdict, string Reason,
    DateTimeOffset RecordedAt, string EvidencePath, string EvidenceSha256);

public sealed record CandidateChecked(string CandidateSha, string RequirementsVersion, string CheckerVersion,
    Verdict Verdict) : IIntegrationEvent
{
    public static EventContract Contract { get; } = new("Verification", "CandidateChecked", 1);
}
