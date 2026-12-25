using Factory.Module.Projects;
using Factory.Module.Projects.Contracts;
using Factory.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Factory.ProjectsTests;

public class ConfigurationTests : PostgresScenario
{
    private ServiceProvider OpenRegistry() =>
        new ServiceCollection().AddProjects(ConnectionString).BuildServiceProvider(validateScopes: true);

    [PostgresFact]
    public async Task Verification_profile_upgrade_retains_old_versions_and_allows_an_explicit_change()
    {
        var services = new ServiceCollection().AddProjects(ConnectionString);
        var context = Assert.Single(services.Select(s => s.ServiceType), t => t.Name == "ProjectsDbContext");
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var db = (DbContext)scope.ServiceProvider.GetRequiredService(context);
        await db.Database.MigrateAsync("MockPermission");
        var project = Guid.NewGuid();
        var version = Guid.NewGuid();
        await ExecuteAsync($"""
            INSERT INTO projects.projects (id, name) VALUES ('{project}', 'Legacy');
            INSERT INTO projects.configuration_versions
                (id, project_id, revision, attempt_limit, billing, on_quota_exhaustion, allow_secondary_mock_subscription)
            VALUES ('{version}', '{project}', 1, 3, 'Subscription', 'AskHuman', true);
            """);
        await db.Database.MigrateAsync();
        var projects = scope.ServiceProvider.GetRequiredService<IProjectRegistry>();
        var before = (await projects.GetCurrentAsync(project))!;
        Assert.Equal(version, before.VersionId);
        Assert.Equal(new ProjectSettings(3, AllowSecondaryMockSubscription: true), before.Settings);
        Assert.Equal(VerificationProfile.TwoFileDotnetV1, before.Settings.Verification);
        var next = await projects.UpdateSettingsAsync(project, version,
            before.Settings with { Verification = VerificationProfile.Kbd01PublicV1 });
        Assert.Equal(2, next.Revision);
        Assert.Equal(VerificationProfile.Kbd01PublicV1, next.Settings.Verification);
        Assert.Equal(next, await projects.GetCurrentAsync(project));
        Assert.Equal(before, await projects.GetVersionAsync(project, version));
    }

    [PostgresFact]
    public async Task Project_commands_are_versioned_and_an_unchanged_list_creates_no_version()
    {
        await using var provider = OpenRegistry();
        await using var scope = provider.CreateAsyncScope();
        var projects = scope.ServiceProvider.GetRequiredService<IProjectRegistry>();
        ProjectSettings With(params string[] checks) => new(3, Verification: VerificationProfile.ProjectCommandsV1,
            Source: new ProjectSource("https://example.invalid/shop", "main", "npm ci", checks, 5));
        var first = await projects.RegisterAsync("Shop", With("npm run lint", "npm test"));

        var read = (await projects.GetCurrentAsync(first.ProjectId))!;
        Assert.Equal(With("npm run lint", "npm test"), read.Settings);
        var same = await projects.UpdateSettingsAsync(first.ProjectId, first.VersionId,
            With("npm run lint", "npm test"));
        Assert.Equal(first.VersionId, same.VersionId);

        var changed = await projects.UpdateSettingsAsync(first.ProjectId, first.VersionId, With("npm test"));
        Assert.Equal(2, changed.Revision);
        Assert.Equal(["npm test"], changed.Settings.Source!.Checks);
        var earlier = (await projects.GetVersionAsync(first.ProjectId, first.VersionId))!;
        Assert.Equal(["npm run lint", "npm test"], earlier.Settings.Source!.Checks);
    }

    [PostgresFact]
    public async Task Restoring_values_creates_a_new_version_and_preserves_the_intervening_decision_inputs()
    {
        ProjectConfiguration initial, lowered, restored;
        await using (var provider = OpenRegistry())
        {
            await using var scope = provider.CreateAsyncScope();
            var projects = scope.ServiceProvider.GetRequiredService<IProjectRegistry>();
            initial = await projects.RegisterAsync("Mock", new ProjectSettings(5));
            Assert.Equal(1, initial.Revision);
            Assert.Equal(BillingMode.Subscription, initial.Settings.Billing);
            Assert.Equal(QuotaPolicy.AskHuman, initial.Settings.OnQuotaExhaustion);
            Assert.Equal(initial, await projects.UpdateSettingsAsync(initial.ProjectId, initial.VersionId,
                new ProjectSettings(5, BillingMode.Subscription, QuotaPolicy.AskHuman)));

            var changed = new ProjectSettings(2, OnQuotaExhaustion: QuotaPolicy.Stop);
            var second = await projects.UpdateSettingsAsync(initial.ProjectId, initial.VersionId, changed);
            lowered = Assert.IsType<ProjectConfiguration>(await projects.GetCurrentAsync(initial.ProjectId));
            Assert.Equal(second, lowered);
            Assert.Equal(changed, lowered.Settings);
            Assert.Equal(2, lowered.Revision);
            restored = await projects.UpdateSettingsAsync(initial.ProjectId, lowered.VersionId, initial.Settings);
        }

        await using var fresh = OpenRegistry();
        await using var read = fresh.CreateAsyncScope();
        var registry = read.ServiceProvider.GetRequiredService<IProjectRegistry>();
        Assert.Equal(3, restored.Revision);
        Assert.NotEqual(initial.VersionId, restored.VersionId);
        Assert.Equal(initial.Settings, restored.Settings);
        Assert.Equal(restored, await registry.GetCurrentAsync(initial.ProjectId));
        Assert.Equal(initial, await registry.GetVersionAsync(initial.ProjectId, initial.VersionId));
        Assert.Equal(lowered, await registry.GetVersionAsync(initial.ProjectId, lowered.VersionId));
        Assert.Equal(3, await CountAsync("SELECT count(*) FROM projects.configuration_versions"));
        Assert.Equal(2, await CountAsync("""
            SELECT count(*) FROM projects.configuration_versions
            WHERE attempt_limit = 5 AND billing = 'Subscription' AND on_quota_exhaustion = 'AskHuman'
            """));
    }

    [PostgresFact]
    public async Task Archival_hides_current_settings_but_preserves_project_scoped_evidence()
    {
        await using var provider = OpenRegistry();
        await using var scope = provider.CreateAsyncScope();
        var projects = scope.ServiceProvider.GetRequiredService<IProjectRegistry>();
        var first = await projects.RegisterAsync("First", new ProjectSettings(3));
        var other = await projects.RegisterAsync("Other", new ProjectSettings(1));
        Assert.Null(await projects.GetVersionAsync(other.ProjectId, first.VersionId));

        await projects.ArchiveAsync(first.ProjectId, first.VersionId);
        Assert.Null(await projects.GetCurrentAsync(first.ProjectId));
        Assert.Equal(first, await projects.GetVersionAsync(first.ProjectId, first.VersionId));
        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            projects.UpdateSettingsAsync(first.ProjectId, first.VersionId, other.Settings));
        Assert.Equal(other, await projects.GetCurrentAsync(other.ProjectId));
    }

    [PostgresFact]
    public async Task Only_one_editor_can_replace_the_same_version()
    {
        await using var provider = OpenRegistry();
        await using var scope = provider.CreateAsyncScope();
        var projects = scope.ServiceProvider.GetRequiredService<IProjectRegistry>();
        var initial = await projects.RegisterAsync("Concurrent", new ProjectSettings(5));

        async Task<Exception?> EditAsync(int limit)
        {
            await using var editor = provider.CreateAsyncScope();
            var registry = editor.ServiceProvider.GetRequiredService<IProjectRegistry>();
            return await Record.ExceptionAsync(() =>
                registry.UpdateSettingsAsync(initial.ProjectId, initial.VersionId, new ProjectSettings(limit)));
        }

        var errors = await Task.WhenAll(EditAsync(2), EditAsync(4));
        Assert.Single(errors, error => error is null);
        Assert.Single(errors, error => error is ProjectVersionConflictException);
        await Assert.ThrowsAsync<ProjectVersionConflictException>(() =>
            projects.ArchiveAsync(initial.ProjectId, initial.VersionId));
        var current = Assert.IsType<ProjectConfiguration>(await projects.GetCurrentAsync(initial.ProjectId));
        Assert.Equal(2, current.Revision);
        Assert.Equal(errors[0] is null ? 2 : 4, current.Settings.AttemptLimit);
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM projects.configuration_versions"));
    }

    [PostgresFact]
    public async Task A_failed_initial_version_cannot_leave_an_unconfigured_project()
    {
        await ExecuteAsync("""
            ALTER TABLE projects.configuration_versions ADD CONSTRAINT force_failure CHECK (false)
            """);
        await using var provider = OpenRegistry();
        await using var scope = provider.CreateAsyncScope();
        var projects = scope.ServiceProvider.GetRequiredService<IProjectRegistry>();
        var error = await Record.ExceptionAsync(() => projects.RegisterAsync("Rollback", new ProjectSettings(1)));
        Assert.Equal("force_failure", Assert.IsType<PostgresException>(error?.GetBaseException()).ConstraintName);
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM projects.projects"));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM projects.configuration_versions"));
    }

    [PostgresFact]
    public async Task PostgreSQL_rejects_rewrites_and_removal_of_configuration_history()
    {
        await using var provider = OpenRegistry();
        await using var scope = provider.CreateAsyncScope();
        var projects = scope.ServiceProvider.GetRequiredService<IProjectRegistry>();
        var first = await projects.RegisterAsync("History", new ProjectSettings(5));
        foreach (var statement in new[]
        {
            "UPDATE projects.configuration_versions SET attempt_limit = 100",
            "DELETE FROM projects.configuration_versions",
            "TRUNCATE projects.configuration_versions"
        })
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(statement));
            Assert.Equal("Configuration versions are append-only", error.MessageText);
        }
        Assert.Equal(first, await projects.GetVersionAsync(first.ProjectId, first.VersionId));
    }
}
