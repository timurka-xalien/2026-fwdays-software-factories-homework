using System.Text.Json;
using System.Text.Json.Nodes;
using Factory.Module.Execution;
using Factory.Module.Execution.Contracts;
using Factory.Module.Execution.Persistence;
using Factory.Module.Execution.Features.Cli;
using Factory.Module.Workflow.Contracts;
using Factory.Tests;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Factory.Infrastructure.Local.LocalRepository;

namespace Factory.WorkflowTests;

public class DraftLookupTests
{
    [Fact]
    public async Task Draft_disappearing_after_the_launch_check_is_never_recreated_by_the_writer()
    {
        using var fixture = new SyntheticRepository();
        await fixture.InitializeAsync();
        var repository = fixture.Repository;
        await FixtureRemoteTests.AddRemoteAsync(repository);
        await using var services = new ServiceCollection().AddExecution(null).BuildServiceProvider();
        var workspace = services.GetRequiredService<IImplementationWorkspace>();
        var taskId = Guid.NewGuid();
        var directory = await workspace.OpenAsync(repository, taskId, fixture.BaseSha);
        await GitAsync(directory, default, "push", "fixture", "HEAD");
        var run = new CliRun
        {
            AttemptId = Guid.NewGuid(), RepositoryRoot = repository.Root, StartingSha = fixture.BaseSha,
            Deadline = DateTimeOffset.UtcNow.AddMinutes(1), Recovery = Reconciliation.Pending,
            Publication = PublicationState.Pending, RemoteStartingSha = fixture.BaseSha,
            Draft = DraftState.Pending, StartingDraftNumber = 73
        };
        var file = Path.Combine(repository.Root, "pull-requests.json");
        File.WriteAllText(file, "[]");
        using var cli = ClaudeAdapter.Launch(directory, run, MockBillingRoute.Subscription);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (cli.ExitCode() == null)
            await Task.Delay(50, limit.Token);
        Assert.Equal(4, cli.ExitCode());
        var sha = await workspace.ReadHeadAsync(repository, taskId, default);
        Assert.NotEqual(fixture.BaseSha, sha);
        Assert.Equal(sha, await FixtureRemote.ReadAsync(repository, taskId, default));
        Assert.Equal("[]", File.ReadAllText(file));
        Assert.True((await FixtureDrafts.FindAsync(repository, taskId, sha, 73, default)).Conflict);
    }

    [Fact]
    public async Task Draft_lookup_requires_one_open_draft_for_the_exact_repository_branches_number_and_commit()
    {
        using var fixture = new SyntheticRepository();
        await fixture.InitializeAsync();
        var repository = fixture.Repository;
        var path = Path.Combine(repository.Root, "pull-requests.json");
        var taskId = Guid.NewGuid();
        var record = new
        {
            Number = 73, Repository = await FixtureRemoteTests.AddRemoteAsync(repository),
            Head = $"refs/heads/factory/{taskId:N}", Base = "refs/heads/main", Sha = fixture.BaseSha, State = "OpenDraft"
        };

        async Task<(bool Conflict, int? Number)> LookupAsync(params object[] entries)
        {
            File.WriteAllText(path, JsonSerializer.Serialize(entries));
            return await FixtureDrafts.FindAsync(repository, taskId, fixture.BaseSha, 73, default);
        }

        Assert.Equal((false, (int?)73), await LookupAsync(record));
        Assert.True((await LookupAsync()).Conflict);
        Assert.True((await LookupAsync(record, record with { Number = 74 })).Conflict);
        foreach (var other in new[]
        {
            record with { Number = 0 }, record with { Number = 74 }, record with { Repository = "other" },
            record with { Head = "refs/heads/other" }, record with { Base = "refs/heads/release" },
            record with { Sha = new string('0', 40) }, record with { State = "Ready" },
            record with { State = "Closed" }, record with { State = "Merged" }
        })
            Assert.True((await LookupAsync(other)).Conflict);
    }
}

public partial class CliRehearsalTests
{
    private string DraftFile => Path.Combine(fixture.Repository.Root, "pull-requests.json");

    private async Task PrepareDraftAsync()
    {
        await FixtureRemoteTests.AddRemoteAsync(fixture.Repository);
        await GitAsync(fixture.Repository.Owner, default, "push", "fixture", "refs/heads/main");
        File.WriteAllText(DraftFile, "[]");
    }

    private async Task RunDraftAsync()
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ICliRehearsal>()
            .RunDraftAsync(attemptId, fixture.Repository, DateTimeOffset.UtcNow.AddMinutes(1), default);
    }

    private async Task<string> InterruptDraftAsync()
    {
        await PrepareDraftAsync();
        using (var agent = await KillControllerAsync("draft"))
            await ReleaseAsync(agent);
        Assert.DoesNotContain("result", ReadLog(Path.Combine(Logs, "stdout")));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM infrastructure.event_log"));
        Assert.Equal(1, await CountAsync("""
            SELECT count(*) FROM execution.cli_runs WHERE draft = 'Pending' AND draft_number IS NULL
              AND starting_draft_number IS NULL AND publication = 'Pending'
            """));
        var sha = await GitAsync(directory, default, "rev-parse", "HEAD");
        Assert.Equal(sha, await FixtureRemote.ReadAsync(fixture.Repository, taskId, default));
        return sha;
    }

    private JsonNode SingleDraft() => Assert.Single(JsonNode.Parse(File.ReadAllText(DraftFile))!.AsArray())!;

    [PostgresFact]
    public async Task Draft_created_before_crash_is_recovered_once_without_rewriting_the_service()
    {
        var sha = await InterruptDraftAsync();
        var draft = SingleDraft();
        Assert.Equal(42, draft["Number"]!.GetValue<int>());
        Assert.Equal(sha, draft["Sha"]!.GetValue<string>());
        Assert.Equal(TaskBranch, draft["Head"]!.GetValue<string>());
        var written = File.GetLastWriteTimeUtc(DraftFile);

        await Task.WhenAll(RecoverAsync(), RecoverAsync());
        await RestartUntilVerifiedAsync(sha);
        await RecoverAsync();
        await RunDraftAsync();
        await CheckRecoveredAsync();
        Assert.Equal(written, File.GetLastWriteTimeUtc(DraftFile));
        Assert.True(JsonNode.DeepEquals(draft, SingleDraft()));
        Assert.Equal(1, await CountAsync($"""
            SELECT count(*) FROM execution.cli_runs r JOIN execution.attempts a ON r.attempt_id = a.id
            JOIN verification.reports v ON v.attempt_id = a.id
            WHERE a.task_id = '{taskId}' AND a.outcome = 'Interrupted' AND r.draft_number = 42
              AND r.draft = 'AtCandidate' AND r.publication = 'AtCandidate' AND r.remote_observed_sha = '{sha}'
              AND v.candidate_sha = r.remote_observed_sha AND v.verdict = 'Passed'
            """));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.attempts"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM infrastructure.event_log WHERE event_type = 'AttemptReported'"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM infrastructure.event_log WHERE event_type = 'CandidateChecked'"));
    }

    [PostgresFact]
    public async Task Draft_empty_first_lookup_preserves_the_push_and_verifies_without_creating_a_PR()
    {
        Signal("skip-draft");
        var sha = await InterruptDraftAsync();
        await RestartUntilVerifiedAsync(sha);
        Assert.Equal("[]", File.ReadAllText(DraftFile));
        Assert.Equal(1, await CountAsync("""
            SELECT count(*) FROM execution.cli_runs WHERE publication = 'AtCandidate'
              AND draft = 'Unconfirmed' AND draft_number IS NULL AND recovery = 'Candidate'
            """));
    }

    [PostgresFact]
    public async Task Draft_multiple_matches_pause_even_if_one_has_the_expected_SHA()
    {
        await InterruptDraftAsync();
        var first = SingleDraft();
        var other = first.DeepClone();
        other["Number"] = 43;
        File.WriteAllText(DraftFile, JsonSerializer.Serialize(new[] { first, other }));
        await AssertDraftPausedAsync("Conflict");
    }

    [PostgresFact]
    public async Task Draft_stale_SHA_cannot_verify_the_new_branch_tip()
    {
        await InterruptDraftAsync();
        var draft = SingleDraft();
        draft["Sha"] = fixture.BaseSha;
        File.WriteAllText(DraftFile, JsonSerializer.Serialize(new[] { draft }));
        await AssertDraftPausedAsync("Conflict");
    }

    [PostgresFact]
    public async Task Draft_unreadable_response_is_distinct_from_an_empty_result()
    {
        await InterruptDraftAsync();
        File.WriteAllText(DraftFile, "[{");
        await AssertDraftPausedAsync("Unknown");
    }

    private async Task AssertDraftPausedAsync(string state)
    {
        var before = File.ReadAllText(DraftFile);
        await AssertPushPausedAsync("AtCandidate");
        Assert.Equal(1, await CountAsync($"SELECT count(*) FROM execution.cli_runs WHERE draft = '{state}' AND draft_number IS NULL"));
        Assert.Equal(before, File.ReadAllText(DraftFile));
    }

    [PostgresFact]
    public async Task Draft_failed_candidate_and_repair_share_one_PR_but_have_independent_verdicts()
    {
        Signal("wrong-output");
        var firstSha = await InterruptDraftAsync();
        var first = SingleDraft();
        // The PR number comes from the service. It need not be the stand-in's default.
        first["Number"] = 73;
        var response = JsonSerializer.Serialize(new[] { first });
        File.WriteAllText(DraftFile, response);
        await RecoverAsync();
        Assert.Equal(WorkflowStatus.AwaitingVerification, (await DeliverAsync()).Status);
        await CheckRecoveredAsync();
        Assert.Equal(WorkflowStatus.Ready, (await DeliverAsync()).Status);
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IContinuationDispatcher>().RunLocalRepairAsync(taskId, default);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.attempts"));
        await scope.ServiceProvider.GetRequiredService<IContinuationDispatcher>().DispatchPendingAsync(default);
        var task = await scope.ServiceProvider.GetRequiredService<ITaskWorkflow>().GetAsync(taskId);
        Assert.NotEqual(attemptId, task!.LastAttemptId);
        attemptId = task.LastAttemptId!.Value;

        // A missing known draft must not authorize a replacement, even on a new attempt.
        File.WriteAllText(DraftFile, "[]");
        await Assert.ThrowsAsync<InvalidOperationException>(RunDraftAsync);
        Assert.False(Directory.Exists(Logs));
        File.WriteAllText(DraftFile, response);
        await RunDraftAsync();
        Assert.True(File.Exists(Path.Combine(directory, "wrong-output")));
        Assert.Contains($"using PR 73. Repair commit {firstSha}. Output mismatch.", WriterArguments());
        var repaired = await GitAsync(directory, default, "rev-parse", "HEAD");
        Assert.NotEqual(firstSha, repaired);
        await RestartUntilVerifiedAsync(repaired);
        var updated = SingleDraft();
        Assert.Equal(73, updated["Number"]!.GetValue<int>());
        Assert.Equal(repaired, updated["Sha"]!.GetValue<string>());
        Assert.Equal(2, await CountAsync($"""
            SELECT count(*) FROM execution.cli_runs r JOIN verification.reports v USING (attempt_id)
            WHERE r.draft = 'AtCandidate' AND r.draft_number = 73 AND r.remote_observed_sha = v.candidate_sha
              AND ((r.starting_draft_number IS NULL AND v.candidate_sha = '{firstSha}' AND v.verdict = 'Failed')
                OR (r.starting_draft_number = 73 AND v.candidate_sha = '{repaired}' AND v.verdict = 'Passed'))
            """));
    }
}
