using System.Text.Json;
using Factory.Api;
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
    private string WriterArguments()
    {
        using var request = JsonDocument.Parse(ReadLog(Path.Combine(Logs, "request.json")));
        return request.RootElement.GetProperty("Arguments").GetString()!;
    }

    private async Task<string> CompleteWriterAsync(IServiceProvider? controller = null)
    {
        Signal("report-success");
        await using var scope = (controller ?? services).CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ICliRehearsal>()
            .RunCandidateAsync(attemptId, fixture.Repository, DateTimeOffset.UtcNow.AddMinutes(1), default);
        Assert.Equal(1, await CountAsync($"""
            SELECT count(*) FROM execution.cli_runs r JOIN execution.attempts a ON a.id = r.attempt_id
            WHERE a.id = '{attemptId}' AND a.outcome = 'Completed' AND r.state = 'Completed'
              AND r.exit_code = 0 AND r.saw_success AND NOT r.capture_gap AND r.records = 3
            """));
        return await GitAsync(directory, default, "rev-parse", "HEAD");
    }

    private async Task<string> QueueRepairAsync(string defect = "wrong-output")
    {
        Signal(defect);
        var rejected = await CompleteWriterAsync();
        Assert.DoesNotContain("Repair commit", WriterArguments());
        var pending = await DeliverAsync();
        Assert.Equal(WorkflowStatus.AwaitingVerification, pending.Status);
        Assert.Equal(rejected, pending.CandidateSha);
        await using var scope = services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        var dispatch = provider.GetRequiredService<IContinuationDispatcher>();
        await dispatch.DispatchPendingAsync(default);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.attempts"));

        await Task.WhenAll(CheckRecoveredAsync(), CheckRecoveredAsync());
        var reason = defect == "wrong-output" ? "OutputMismatch" : "CompilationFailed";
        Assert.Equal(1, await CountAsync($"""
            SELECT count(*) FROM verification.reports WHERE attempt_id = '{attemptId}'
              AND candidate_sha = '{rejected}' AND verdict = 'Failed' AND reason = '{reason}'
            """));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM workflow.continuations"));
        Assert.Equal(WorkflowStatus.Ready, (await DeliverAsync()).Status);
        return rejected;
    }

    private async Task<string> RegisterRepairAsync(string defect = "wrong-output")
    {
        var rejected = await QueueRepairAsync(defect);
        await using var scope = services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        await provider.GetRequiredService<IContinuationDispatcher>().DispatchPendingAsync(default);
        var retry = await provider.GetRequiredService<ITaskWorkflow>().GetAsync(taskId);
        Assert.NotEqual(attemptId, retry!.LastAttemptId);
        attemptId = retry.LastAttemptId!.Value;
        return rejected;
    }

    [PostgresFact]
    public async Task Completed_writer_requires_a_failed_verdict_before_retry_and_a_pass_for_the_repair()
    {
        var rejected = await RegisterRepairAsync();
        // A fresh controller must reconstruct the instruction from durable state.
        await using var fresh = FactoryHost.Build([$"--ConnectionStrings:Factory={ConnectionString}"]);
        var repaired = await CompleteWriterAsync(fresh.Services);
        Assert.True(File.Exists(Path.Combine(directory, "wrong-output")));
        Assert.Equal($"-p --output-format stream-json --verbose \"Prepare the synthetic fixture for attempt {attemptId:N}" +
            $". Repair commit {rejected}. Output mismatch. Print exactly ready without a trailing newline.\"", WriterArguments());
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
    public async Task Repair_feedback_for_compilation_uses_public_file_names_without_build_logs()
    {
        var rejected = await RegisterRepairAsync("missing-source");
        Assert.DoesNotContain("Message.cs", await GitAsync(directory, default, "ls-tree", "--name-only", rejected));
        var repaired = await CompleteWriterAsync();
        Assert.True(File.Exists(Path.Combine(directory, "missing-source")));
        Assert.Equal($"-p --output-format stream-json --verbose \"Prepare the synthetic fixture for attempt {attemptId:N}" +
            $". Repair commit {rejected}. Compilation failed. Check that Program.cs and Message.cs build together.\"", WriterArguments());
        Assert.Contains("Message.cs", await GitAsync(directory, default, "ls-tree", "--name-only", repaired));
        await RestartUntilVerifiedAsync(repaired);
    }

    [PostgresFact]
    public async Task Repair_feedback_cannot_authorize_changes_to_an_unexpected_commit()
    {
        await RegisterRepairAsync();
        SyntheticRepository.Write(directory, "Program.cs", "System.Console.Write(Message.Text);");
        var later = await SyntheticRepository.CommitAsync(directory, "Program.cs");
        await AssertRepairPausedAsync("branch moved");
        Assert.Equal(later, await GitAsync(directory, default, "rev-parse", "HEAD"));
    }

    [PostgresFact]
    public async Task Repair_feedback_requires_intact_evidence_even_after_registration()
    {
        await RegisterRepairAsync();
        var file = Assert.Single(Directory.GetFiles(Path.Combine(fixture.Repository.Root, "evidence")));
        await File.AppendAllTextAsync(file, "changed");
        await AssertRepairPausedAsync("verification evidence");
    }

    [PostgresFact]
    public async Task Repair_feedback_never_forwards_unknown_diagnostics()
    {
        await RegisterRepairAsync();
        await ExecuteAsync("UPDATE verification.reports SET reason = 'OutputMismatch. private diagnostic'");
        await AssertRepairPausedAsync("verification evidence");
    }

    private async Task AssertRepairPausedAsync(string explanation)
    {
        await using var scope = services.CreateAsyncScope();
        var cli = scope.ServiceProvider.GetRequiredService<ICliRehearsal>();
        for (var i = 0; i < 2; i++)
            await cli.RunCandidateAsync(attemptId, fixture.Repository, DateTimeOffset.UtcNow.AddMinutes(1), default);
        var paused = await DeliverAsync();
        Assert.Equal(WorkflowStatus.WaitingForHuman, paused.Status);
        Assert.Equal(QuestionKind.Recovery, paused.Kind);
        Assert.Contains(explanation, paused.Question);
        Assert.DoesNotContain("private diagnostic", paused.Question);
        Assert.False(Directory.Exists(Logs));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM workflow.questions WHERE kind = 'Recovery'"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.cli_runs"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM verification.reports"));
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
