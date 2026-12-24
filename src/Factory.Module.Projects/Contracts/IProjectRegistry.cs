namespace Factory.Module.Projects.Contracts;

public interface IProjectRegistry
{
    Task<ProjectConfiguration> RegisterAsync(string name, ProjectSettings settings,
        CancellationToken cancellationToken = default);

    Task<ProjectConfiguration> UpdateSettingsAsync(Guid projectId, Guid expectedVersionId,
        ProjectSettings settings, CancellationToken cancellationToken = default);

    Task ArchiveAsync(Guid projectId, Guid expectedVersionId, CancellationToken cancellationToken = default);

    // Returns null for unknown or archived projects. Use this read for new decisions.
    Task<ProjectConfiguration?> GetCurrentAsync(Guid projectId, CancellationToken cancellationToken = default);

    // Historical evidence remains available after archival.
    Task<ProjectConfiguration?> GetVersionAsync(Guid projectId, Guid versionId,
        CancellationToken cancellationToken = default);
}

public sealed record ProjectConfiguration(
    Guid ProjectId, Guid VersionId, int Revision, DateTimeOffset RecordedAt, ProjectSettings Settings);

public sealed record ProjectSettings(
    int AttemptLimit,
    BillingMode Billing = BillingMode.Subscription,
    QuotaPolicy OnQuotaExhaustion = QuotaPolicy.AskHuman,
    bool AllowSecondaryMockSubscription = false,
    VerificationProfile Verification = VerificationProfile.TwoFileDotnetV1);

public enum BillingMode { Subscription, Api }
public enum QuotaPolicy { AskHuman, WaitForReset, SwitchProvider, Stop }
public enum VerificationProfile { TwoFileDotnetV1, Kbd01PublicV1 }

public sealed class ProjectVersionConflictException(Guid projectId)
    : InvalidOperationException($"Project {projectId} has changed. Reload the current configuration before editing.");
