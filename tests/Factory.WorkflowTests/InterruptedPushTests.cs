using Factory.Module.Execution.Contracts;
using Factory.Module.Execution.Features.Cli;
using Factory.Module.Workflow.Contracts;
using Factory.Tests;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Factory.Infrastructure.Local.LocalRepository;

namespace Factory.WorkflowTests;

public partial class CliRehearsalTests
{
    private string TaskBranch => $"refs/heads/factory/{taskId:N}";

    private async Task RunPushAsync()
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ICliRehearsal>()
            .RunPushAsync(attemptId, fixture.Repository, DateTimeOffset.UtcNow.AddMinutes(1), default);
    }

    private async Task<string> InterruptPushAsync()
    {
        using (var agent = await KillControllerAsync("push"))
            await ReleaseAsync(agent);
        Assert.DoesNotContain("result", ReadLog(Path.Combine(Logs, "stdout")));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM infrastructure.event_log"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.cli_runs WHERE publication = 'Pending'"));
        return await GitAsync(directory, default, "rev-parse", "HEAD");
    }

    [PostgresFact]
    public async Task Push_accepted_before_crash_is_reconciled_once_and_verified_independently()
    {
        await FixtureRemoteTests.AddRemoteAsync(fixture.Repository);
        var sha = await InterruptPushAsync();
        Assert.NotEqual(fixture.BaseSha, sha);
        Assert.Equal(sha, await FixtureRemote.ReadAsync(fixture.Repository, taskId, default));
        // A stale local tracking ref must not influence the controller.
        await GitAsync(directory, default, "update-ref", $"refs/remotes/fixture/factory/{taskId:N}", fixture.BaseSha);
        await Task.WhenAll(RecoverAsync(), RecoverAsync());
        await RestartUntilVerifiedAsync(sha);
        await RunPushAsync();
        await RecoverAsync();
        await CheckRecoveredAsync();
        Assert.Equal(1, await CountAsync($"""
            SELECT count(*) FROM execution.cli_runs r JOIN execution.attempts a ON r.attempt_id = a.id
            JOIN verification.reports v ON v.attempt_id = a.id
            WHERE r.publication = 'AtCandidate' AND r.remote_starting_sha IS NULL AND r.remote_observed_sha = '{sha}'
              AND r.recovered_sha = r.remote_observed_sha AND a.outcome = 'Interrupted'
              AND v.candidate_sha = r.recovered_sha AND v.verdict = 'Passed'
            """));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.attempts"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM infrastructure.event_log WHERE event_type = 'AttemptReported'"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM infrastructure.event_log WHERE event_type = 'CandidateChecked'"));
        Assert.Equal(fixture.BaseSha, await GitAsync(directory, default, "rev-parse", $"refs/remotes/fixture/factory/{taskId:N}"));
    }

    [PostgresFact]
    public async Task Push_missing_on_first_commit_verifies_locally_without_creating_a_branch()
    {
        await FixtureRemoteTests.AddRemoteAsync(fixture.Repository);
        Signal("skip-push");
        var sha = await InterruptPushAsync();
        await RestartUntilVerifiedAsync(sha);
        Assert.Null(await FixtureRemote.ReadAsync(fixture.Repository, taskId, default));
        Assert.Equal(1, await CountAsync($"""
            SELECT count(*) FROM execution.cli_runs WHERE publication = 'Unconfirmed'
              AND remote_starting_sha IS NULL AND remote_observed_sha IS NULL AND recovered_sha = '{sha}'
            """));
    }

    [PostgresFact]
    public async Task Push_unchanged_existing_branch_keeps_the_candidate_and_does_not_repeat_the_push()
    {
        await FixtureRemoteTests.AddRemoteAsync(fixture.Repository);
        await GitAsync(directory, default, "push", "fixture", TaskBranch);
        Signal("skip-push");
        await RunPushAsync();
        var sha = await GitAsync(directory, default, "rev-parse", "HEAD");
        Assert.Equal(sha, (await DeliverAsync()).CandidateSha);
        Assert.Equal(fixture.BaseSha, await FixtureRemote.ReadAsync(fixture.Repository, taskId, default));
        Assert.Equal(1, await CountAsync($"""
            SELECT count(*) FROM execution.cli_runs WHERE publication = 'Unconfirmed'
              AND remote_starting_sha = '{fixture.BaseSha}' AND remote_observed_sha = remote_starting_sha
              AND recovered_sha = '{sha}' AND recovered_sha <> remote_starting_sha
            """));
    }

    [PostgresFact]
    public async Task Push_followed_by_another_remote_commit_pauses_without_overwriting_it()
    {
        var path = await FixtureRemoteTests.AddRemoteAsync(fixture.Repository);
        var sha = await InterruptPushAsync();
        var other = await GitAsync(path, default, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
            "commit-tree", sha + "^{tree}", "-p", sha, "-m", "Another writer");
        await GitAsync(path, default, "update-ref", TaskBranch, other, sha);
        await AssertPushPausedAsync("Unexpected");
        Assert.Equal(other, await FixtureRemote.ReadAsync(fixture.Repository, taskId, default));
        Assert.Equal(1, await CountAsync($"SELECT count(*) FROM execution.cli_runs WHERE remote_observed_sha = '{other}'"));
    }

    [PostgresFact]
    public async Task Push_deleted_existing_remote_branch_is_distinct_from_an_absent_first_branch()
    {
        var path = await FixtureRemoteTests.AddRemoteAsync(fixture.Repository);
        await GitAsync(directory, default, "push", "fixture", TaskBranch);
        var sha = await InterruptPushAsync();
        await GitAsync(path, default, "update-ref", "-d", TaskBranch, sha);
        await AssertPushPausedAsync("Unexpected");
        Assert.Null(await FixtureRemote.ReadAsync(fixture.Repository, taskId, default));
    }

    [PostgresFact]
    public async Task Push_unreadable_remote_is_distinct_from_an_absent_branch()
    {
        var path = await FixtureRemoteTests.AddRemoteAsync(fixture.Repository);
        await InterruptPushAsync();
        // Corrupt the disposable repository config. A failed lookup cannot establish absence.
        File.WriteAllText(Path.Combine(path, "config"), "[invalid");
        await AssertPushPausedAsync("Unknown");
    }

    [PostgresFact]
    public async Task Push_matching_remote_cannot_override_a_wrong_attempt_marker()
    {
        await FixtureRemoteTests.AddRemoteAsync(fixture.Repository);
        Signal("unrelated");
        var sha = await InterruptPushAsync();
        Assert.Equal(sha, await FixtureRemote.ReadAsync(fixture.Repository, taskId, default));
        await AssertPushPausedAsync("Unknown");
    }

    [PostgresFact]
    public async Task Push_without_a_commit_and_no_remote_change_preserves_edits_for_retry()
    {
        await FixtureRemoteTests.AddRemoteAsync(fixture.Repository);
        Signal("edits-only");
        await RunPushAsync();
        Assert.Equal(WorkflowStatus.Ready, (await DeliverAsync()).Status);
        Assert.Equal(1, await CountAsync("""
            SELECT count(*) FROM execution.cli_runs WHERE publication = 'Unchanged' AND recovery = 'NoCommit'
            """));
        Assert.True(File.Exists(Path.Combine(directory, "Message.cs")));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM verification.reports"));
    }

    [PostgresFact]
    public async Task Push_rejects_a_different_starting_commit_before_launch_and_preserves_local_only_modes()
    {
        await FixtureRemoteTests.AddRemoteAsync(fixture.Repository);
        SyntheticRepository.Write(fixture.Repository.Owner, "note.txt", "Another writer");
        await SyntheticRepository.CommitAsync(fixture.Repository.Owner, "note.txt");
        await GitAsync(fixture.Repository.Owner, default, "push", "fixture", $"HEAD:{TaskBranch}");
        await Assert.ThrowsAsync<InvalidOperationException>(RunPushAsync);
        await Assert.ThrowsAsync<InvalidOperationException>(RunCandidateAsync);
        Assert.False(Directory.Exists(Logs));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM execution.cli_runs"));
    }

    private async Task AssertPushPausedAsync(string publication)
    {
        await RecoverAsync();
        var task = await DeliverAsync();
        Assert.Equal(WorkflowStatus.WaitingForHuman, task.Status);
        Assert.Equal(QuestionKind.Recovery, task.Kind);
        await CheckRecoveredAsync();
        Assert.Equal(1, await CountAsync($"""
            SELECT count(*) FROM execution.cli_runs WHERE publication = '{publication}'
              AND recovery = 'Uncertain' AND recovered_sha IS NULL
            """));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM workflow.continuations"));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM verification.reports"));
    }
}
