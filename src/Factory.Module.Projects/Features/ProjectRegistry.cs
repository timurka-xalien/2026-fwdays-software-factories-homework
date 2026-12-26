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
            Verification = settings.Verification,
            Source = settings.Source,
            Agent = settings.Agent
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
        if ((settings.Verification == VerificationProfile.ProjectCommandsV1) != (settings.Source != null))
            throw new ArgumentException("Project commands need a source, and only they use one.", nameof(settings));
        if (settings.Source is { } source)
            Validate(source);
        if (settings.Agent is { } agent)
        {
            // Both become command-line values, so neither may look like an option or hold a space.
            if (!IsName(agent.Name) || agent.Model != null && !IsName(agent.Model))
                throw new ArgumentException("An agent and a model are single words.", nameof(settings));
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(agent.TimeLimitMinutes);
        }
    }

    private static bool IsName(string? value)
        => !string.IsNullOrEmpty(value) && value[0] != '-' && !value.Any(char.IsWhiteSpace);

    private static void Validate(ProjectSource source)
    {
        // A relative path would mean a different folder depending on where the controller was started.
        var url = Uri.TryCreate(source.Repository, UriKind.Absolute, out var uri) && !uri.IsFile ? uri : null;
        if (string.IsNullOrWhiteSpace(source.Repository) || !(url != null || source.Repository.StartsWith("git@") ||
                Path.IsPathFullyQualified(source.Repository)))
            throw new ArgumentException("The repository must be an absolute path or a URL.", nameof(source));
        // Settings versions are kept for good, so they must not hold a token.
        if (url?.Scheme is "http" or "https" && url.UserInfo != "")
            throw new ArgumentException("Remove the credentials from the repository URL.", nameof(source));
        ArgumentException.ThrowIfNullOrWhiteSpace(source.Base);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(source.CommandTimeoutMinutes);
        // No checks yet means the project is not set up. It gets no coding task and no commit of it can pass.
        // cmd.exe runs only the first line of a multi-line command.
        if (source.Checks is null || !source.Checks.All(IsOneLine) ||
            source.Setup != null && !IsOneLine(source.Setup))
            throw new ArgumentException("Each command must be one non-empty line.", nameof(source));
    }

    private static bool IsOneLine(string? command)
        => !string.IsNullOrWhiteSpace(command) && command.AsSpan().IndexOfAny('\r', '\n') < 0;
}
