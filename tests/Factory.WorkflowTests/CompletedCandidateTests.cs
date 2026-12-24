using Factory.Module.Execution.Contracts;
using Factory.Module.Projects.Contracts;
using Factory.Module.Workflow.Contracts;
using Factory.Tests;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Factory.Infrastructure.Local.LocalRepository;

namespace Factory.WorkflowTests;

public partial class CliRehearsalTests
{
    private async Task<string> CompleteWriterAsync()
    {
        Signal("report-success");
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ICliRehearsal>()
            .RunCandidateAsync(attemptId, fixture.Repository, DateTimeOffset.UtcNow.AddMinutes(1), default);
        Assert.Equal(1, await CountAsync($"""
            SELECT count(*) FROM execution.cli_runs r JOIN execution.attempts a ON a.id = r.attempt_id
            WHERE a.id = '{attemptId}' AND a.outcome = 'Completed' AND r.state = 'Completed'
              AND r.exit_code = 0 AND r.saw_success AND NOT r.capture_gap AND r.records = 3
            """));
        return await GitAsync(directory, default, "rev-parse", "HEAD");
    }

    [PostgresFact]
    public async Task Completed_writer_requires_a_failed_verdict_before_retry_and_a_pass_for_the_repair()
    {
        Signal("wrong-output");
        var rejected = await CompleteWriterAsync();
        var pending = await DeliverAsync();
        Assert.Equal(WorkflowStatus.AwaitingVerification, pending.Status);
        Assert.Equal(rejected, pending.CandidateSha);
        await using var scope = services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        var dispatch = provider.GetRequiredService<IContinuationDispatcher>();
        await dispatch.DispatchPendingAsync(default);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.attempts"));

        await Task.WhenAll(CheckRecoveredAsync(), CheckRecoveredAsync());
        Assert.Equal(1, await CountAsync($"""
            SELECT count(*) FROM verification.reports WHERE attempt_id = '{attemptId}'
              AND candidate_sha = '{rejected}' AND verdict = 'Failed' AND reason = 'OutputMismatch'
            """));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM workflow.continuations"));
        Assert.Equal(WorkflowStatus.Ready, (await DeliverAsync()).Status);
        await dispatch.DispatchPendingAsync(default);
        var retry = await provider.GetRequiredService<ITaskWorkflow>().GetAsync(taskId);
        Assert.NotEqual(attemptId, retry!.LastAttemptId);
        attemptId = retry.LastAttemptId!.Value;

        File.Delete(Path.Combine(directory, "wrong-output"));
        var repaired = await CompleteWriterAsync();
        Assert.NotEqual(rejected, repaired);
        Assert.Equal(rejected, await GitAsync(directory, default, "rev-parse", "HEAD^"));
        await RestartUntilVerifiedAsync(repaired);
        await CheckRecoveredAsync();
        Assert.Equal(2, await CountAsync($"""
            SELECT count(*) FROM execution.attempts a JOIN execution.cli_runs r ON r.attempt_id = a.id
            JOIN workflow.continuations w USING (attempt_id) JOIN verification.reports v USING (attempt_id)
            WHERE a.outcome = 'Completed' AND r.recovery = 'Candidate' AND r.recovered_sha = w.candidate_sha
              AND w.candidate_sha = v.candidate_sha AND
              ((v.candidate_sha = '{rejected}' AND v.verdict = 'Failed') OR
               (v.candidate_sha = '{repaired}' AND v.verdict = 'Passed' AND v.reason = 'ExactOutput'))
            """));
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM infrastructure.event_log WHERE event_type = 'CandidateChecked'"));
    }

    [PostgresFact]
    public async Task Completed_writer_pins_the_commit_before_event_delivery_even_if_HEAD_moves()
    {
        var candidate = await CompleteWriterAsync();
        SyntheticRepository.Write(directory, "Program.cs", "System.Console.WriteLine(Message.Text);");
        var later = await SyntheticRepository.CommitAsync(directory, "Program.cs");
        Assert.NotEqual(candidate, later);
        await RestartUntilVerifiedAsync(candidate);
        Assert.Equal(later, await GitAsync(directory, default, "rev-parse", "HEAD"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM verification.reports"));
    }

    [PostgresFact]
    public async Task Completed_writer_without_a_commit_keeps_edits_and_rechecks_the_attempt_limit()
    {
        Signal("edits-only");
        Assert.Equal(fixture.BaseSha, await CompleteWriterAsync());
        var ready = await DeliverAsync();
        Assert.Equal(WorkflowStatus.Ready, ready.Status);
        Assert.Null(ready.CandidateSha);
        await using var scope = services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        await provider.GetRequiredService<IProjectRegistry>()
            .UpdateSettingsAsync(ready.ProjectId, ready.StartVersionId, new ProjectSettings(1));
        await provider.GetRequiredService<IContinuationDispatcher>().DispatchPendingAsync(default);
        await CheckRecoveredAsync();
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.cli_runs WHERE recovery = 'NoCommit'"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM workflow.continuations WHERE number = 2 AND denied_because = 'AttemptLimit'"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.attempts"));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM verification.reports"));
        Assert.Equal("System.Console.Write(Message.Text);", File.ReadAllText(Path.Combine(directory, "Program.cs")));
    }

    [PostgresFact]
    public async Task Completed_writer_with_an_unrelated_commit_pauses_without_accepting_or_retrying()
    {
        Signal("unrelated");
        await CompleteWriterAsync();
        var paused = await DeliverAsync();
        Assert.Equal(WorkflowStatus.WaitingForHuman, paused.Status);
        Assert.Equal(QuestionKind.Recovery, paused.Kind);
        Assert.Null(paused.CandidateSha);
        await CheckRecoveredAsync();
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.cli_runs WHERE recovery = 'Uncertain'"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM workflow.continuations"));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM verification.reports"));
    }
}
