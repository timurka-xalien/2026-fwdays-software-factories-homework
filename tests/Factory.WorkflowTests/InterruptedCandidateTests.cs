using Factory.Api;
using Factory.Infrastructure.Local;
using Factory.Module.Execution.Contracts;
using Factory.Module.Projects.Contracts;
using Factory.Module.Verification.Contracts;
using Factory.Module.Workflow.Contracts;
using Factory.Tests;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Factory.WorkflowTests;

public partial class CliRehearsalTests
{
    private async Task RunCandidateAsync()
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ICliRehearsal>()
            .RunCandidateAsync(attemptId, fixture.Repository, DateTimeOffset.UtcNow.AddMinutes(1), default);
        Assert.Equal(1, await CountAsync("""
            SELECT count(*) FROM execution.cli_runs WHERE state = 'NonzeroExit' AND exit_code = 4 AND NOT saw_success
            """));
    }

    private async Task CheckRecoveredAsync()
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ICandidateReview>().CheckRecoveredAsync();
    }

    private async Task RestartUntilVerifiedAsync(string sha)
    {
        await using var controller = FactoryHost.Build(["--Logging:LogLevel:Default=Warning",
            "--Factory:EnableCliRehearsalRecovery=true", "--Factory:EnableMockExecution=false",
            "--urls=http://127.0.0.1:0", $"--ConnectionStrings:Factory={ConnectionString}"]);
        await controller.StartAsync();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            await using var scope = controller.Services.CreateAsyncScope();
            var workflow = scope.ServiceProvider.GetRequiredService<ITaskWorkflow>();
            while (true)
            {
                var task = (await workflow.GetAsync(taskId, timeout.Token))!;
                if (task.Status is not (WorkflowStatus.AwaitingOutcome or WorkflowStatus.AwaitingVerification))
                {
                    Assert.Equal(WorkflowStatus.Verified, task.Status);
                    Assert.Equal(sha, task.CandidateSha);
                    return;
                }
                await Task.Delay(200, timeout.Token);
            }
        }
        finally { await controller.StopAsync(); }
    }

    [PostgresFact]
    public async Task Commit_during_downtime_survives_two_restarts_as_one_verified_interruption()
    {
        using (var agent = await KillControllerAsync("candidate"))
            await ReleaseAsync(agent);
        var sha = await LocalRepository.GitAsync(directory, default, "rev-parse", "HEAD");
        Assert.NotEqual(fixture.BaseSha, sha);
        Assert.DoesNotContain("result", ReadLog(Path.Combine(Logs, "stdout")));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM infrastructure.event_log"));

        await RestartUntilVerifiedAsync(sha);
        await RestartUntilVerifiedAsync(sha);
        await RecoverAsync();
        await CheckRecoveredAsync();
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.attempts WHERE outcome = 'Interrupted'"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM workflow.continuations"));
        Assert.Equal(1, await CountAsync($"""
            SELECT count(*) FROM execution.cli_runs r JOIN workflow.continuations w USING (attempt_id)
            JOIN verification.reports v USING (attempt_id)
            WHERE r.recovered_sha = '{sha}' AND r.recovery = 'Candidate' AND w.reaction = 'VerifyRecovered'
              AND w.candidate_sha = r.recovered_sha AND v.candidate_sha = w.candidate_sha AND v.verdict = 'Passed'
            """));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM infrastructure.event_log WHERE event_type = 'CandidateChecked'"));
        Assert.Single(Directory.GetFiles(Path.Combine(fixture.Repository.Root, "evidence")));
    }

    [PostgresFact]
    public async Task Recovered_failure_uses_pinned_SHA_then_checks_current_retry_permission()
    {
        Signal("wrong-output");
        await RunCandidateAsync();
        var sha = await LocalRepository.GitAsync(directory, default, "rev-parse", "HEAD");
        SyntheticRepository.Write(directory, "Program.cs", "System.Console.Write(Message.Text);");
        var later = await SyntheticRepository.CommitAsync(directory, "Program.cs");
        Assert.NotEqual(sha, later);

        var pending = await DeliverAsync();
        Assert.Equal(WorkflowStatus.AwaitingVerification, pending.Status);
        Assert.Equal(sha, pending.CandidateSha);
        await using var scope = services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        await Assert.ThrowsAsync<InvalidOperationException>(() => provider.GetRequiredService<ICandidateReview>()
            .CheckAsync(fixture.Repository, taskId));
        var dispatcher = provider.GetRequiredService<IContinuationDispatcher>();
        await dispatcher.DispatchPendingAsync(default);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM workflow.continuations"));

        await Task.WhenAll(CheckRecoveredAsync(), CheckRecoveredAsync());
        await CheckRecoveredAsync();
        var report = await provider.GetRequiredService<ICandidateVerifier>().FindAsync(attemptId);
        Assert.NotNull(report);
        Assert.Equal(sha, report.CandidateSha);
        Assert.Equal(Verdict.Failed, report.Verdict);
        Assert.Equal("OutputMismatch", report.Reason);
        Assert.Single(Directory.GetFiles(Path.Combine(fixture.Repository.Root, "evidence")));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM workflow.continuations"));

        Assert.Equal(WorkflowStatus.Ready, (await DeliverAsync()).Status);
        var version = await provider.GetRequiredService<IProjectRegistry>()
            .UpdateSettingsAsync(pending.ProjectId, pending.StartVersionId, new ProjectSettings(1));
        await dispatcher.DispatchPendingAsync(default);
        Assert.Equal(1, await CountAsync($"""
            SELECT count(*) FROM workflow.continuations WHERE number = 2 AND denied_because = 'AttemptLimit'
              AND dispatch_version_id = '{version.VersionId}' AND attempt_id IS NULL
            """));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.attempts"));
    }

    [PostgresFact]
    public async Task Uncommitted_edits_survive_retry_evaluation_without_verifying_the_base()
    {
        Signal("edits-only");
        await RunCandidateAsync();
        Assert.Equal(WorkflowStatus.Ready, (await DeliverAsync()).Status);
        await CheckRecoveredAsync();
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM verification.reports"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.cli_runs WHERE recovery = 'NoCommit'"));
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM workflow.continuations"));
        Assert.Equal(fixture.BaseSha, await LocalRepository.GitAsync(directory, default, "rev-parse", "HEAD"));
        Assert.Contains("?? Message.cs", await LocalRepository.GitAsync(directory, default, "status", "--porcelain"));
    }

    [PostgresFact]
    public async Task A_direct_child_marked_for_another_attempt_requires_review()
    {
        Signal("unrelated");
        await RunCandidateAsync();
        await AssertPausedAsync("NonzeroExit");
        await CheckRecoveredAsync();
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM verification.reports"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.cli_runs WHERE recovery = 'Uncertain'"));
    }

    [PostgresFact]
    public async Task A_marked_grandchild_after_controller_death_requires_review()
    {
        using (var agent = await KillControllerAsync("candidate"))
            await ReleaseAsync(agent);
        await LocalRepository.GitAsync(directory, default, "-c", "user.name=Fixture", "-c",
            "user.email=fixture@example.invalid", "commit", "--allow-empty", "-m", "Extra commit",
            "-m", $"Factory-Attempt: {attemptId:N}");
        await RecoverAsync();
        Assert.Equal(WorkflowStatus.WaitingForHuman, (await DeliverAsync()).Status);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.cli_runs WHERE recovery = 'Uncertain'"));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM verification.reports"));
    }

    [PostgresFact]
    public async Task Missing_recovered_repository_pauses_without_replacement()
    {
        await RunCandidateAsync();
        Assert.Equal(WorkflowStatus.AwaitingVerification, (await DeliverAsync()).Status);
        await ExecuteAsync("UPDATE execution.cli_runs SET repository_root = repository_root || '/unavailable'");
        await CheckRecoveredAsync();
        Assert.Equal(WorkflowStatus.NeedsReview, (await DeliverAsync()).Status);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM workflow.continuations WHERE verdict_version_id IS NOT NULL"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM workflow.continuations"));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM verification.reports"));
    }
}
