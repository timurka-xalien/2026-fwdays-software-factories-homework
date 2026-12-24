using Factory.Module.Projects.Contracts;
using Factory.Module.Projects.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Factory.Module.Projects.Features;

internal sealed class ProjectRegistry(ProjectsDbContext db) : IProjectRegistry
{
    public async Task<ProjectConfiguration> RegisterAsync(string name, ProjectSettings settings,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Validate(settings);

        var project = new Project { Name = name.Trim() };
        db.Projects.Add(project);
        var first = StageVersion(project.Id, 1, settings);
        await db.SaveChangesAsync(cancellationToken);
        return first.ToContract();
    }

    public async Task<ProjectConfiguration> UpdateSettingsAsync(Guid projectId, Guid expectedVersionId,
        ProjectSettings settings, CancellationToken cancellationToken = default)
    {
        Validate(settings);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var current = await LockForEditAsync(projectId, expectedVersionId, cancellationToken);
        if (settings == current.Settings)
            return current;

        var next = StageVersion(projectId, checked(current.Revision + 1), settings);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return next.ToContract();
    }

    public async Task ArchiveAsync(Guid projectId, Guid expectedVersionId, CancellationToken cancellationToken = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockForEditAsync(projectId, expectedVersionId, cancellationToken);
        await db.Projects.Where(p => p.Id == projectId)
            .ExecuteUpdateAsync(set => set.SetProperty(p => p.ArchivedAt, DateTimeOffset.UtcNow), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<ProjectConfiguration?> GetCurrentAsync(Guid projectId,
        CancellationToken cancellationToken = default)
    {
        var current = await db.Versions.AsNoTracking()
            .Where(v => v.ProjectId == projectId && db.Projects.Any(p => p.Id == v.ProjectId && p.ArchivedAt == null))
            .OrderByDescending(v => v.Revision)
            .FirstOrDefaultAsync(cancellationToken);
        return current?.ToContract();
    }

    public async Task<ProjectConfiguration?> GetVersionAsync(Guid projectId, Guid versionId,
        CancellationToken cancellationToken = default)
    {
        var version = await db.Versions.AsNoTracking()
            .SingleOrDefaultAsync(v => v.ProjectId == projectId && v.Id == versionId, cancellationToken);
        return version?.ToContract();
    }

    private async Task<ProjectConfiguration> LockForEditAsync(Guid projectId, Guid expectedVersionId,
        CancellationToken cancellationToken)
    {
        // Serialize edits and archival per project. Read the latest revision after acquiring the lock
        // so a writer that waited for another commit sees that commit under READ COMMITTED.
        await db.Database.ExecuteSqlAsync(
            $"SELECT id FROM projects.projects WHERE id = {projectId} FOR UPDATE", cancellationToken);
        var current = await GetCurrentAsync(projectId, cancellationToken)
            ?? throw new KeyNotFoundException($"No active project with ID {projectId}.");
        if (current.VersionId != expectedVersionId)
            throw new ProjectVersionConflictException(projectId);

        return current;
    }

    private ConfigurationVersion StageVersion(Guid projectId, int revision, ProjectSettings settings)
    {
        var version = new ConfigurationVersion
        {
            ProjectId = projectId,
            Revision = revision,
            AttemptLimit = settings.AttemptLimit,
            Billing = settings.Billing,
            OnQuotaExhaustion = settings.OnQuotaExhaustion,
            AllowSecondaryMockSubscription = settings.AllowSecondaryMockSubscription,
            Verification = settings.Verification
        };
        db.Versions.Add(version);
        return version;
    }

    private static void Validate(ProjectSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(settings.AttemptLimit);
        if (!Enum.IsDefined(settings.Billing) || !Enum.IsDefined(settings.OnQuotaExhaustion))
            throw new ArgumentException("Unknown billing mode or quota policy.", nameof(settings));
        if (!Enum.IsDefined(settings.Verification))
            throw new ArgumentException("Unknown verification profile.", nameof(settings));
    }
}
