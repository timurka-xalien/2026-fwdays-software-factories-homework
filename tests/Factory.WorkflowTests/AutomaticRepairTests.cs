using Factory.Api;
using Factory.Module.Execution.Contracts;
using Factory.Module.Projects.Contracts;
using Factory.Module.Workflow.Contracts;
using Factory.Tests;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using static Factory.Infrastructure.Local.LocalRepository;

namespace Factory.WorkflowTests;

public partial class CliRehearsalTests
{
    private WebApplication RepairHost(bool mock = false, bool recover = true) => FactoryHost.Build([
        "--Logging:LogLevel:Default=Warning", "--urls=http://127.0.0.1:0",
        $"--ConnectionStrings:Factory={ConnectionString}", $"--Factory:EnableMockExecution={mock}",
        $"--Factory:EnableCliRehearsalRecovery={recover}", $"--Factory:CliRepairTaskId={taskId}"]);

    private Task WaitForStatusAsync(WorkflowStatus status) => WaitUntilAsync(async () =>
        await CountAsync($"SELECT count(*) FROM workflow.tasks WHERE id = '{taskId}' AND status = '{status}'") == 1,
        timeoutSeconds: 120);

    [PostgresFact]
    public async Task Automatic_repair_two_restarted_controllers_launch_one_writer_and_verify_its_child()
    {
        var rejected = await QueueRepairAsync();
        await using var scope = services.CreateAsyncScope();
        var workflow = scope.ServiceProvider.GetRequiredService<ITaskWorkflow>();
        var other = await workflow.StartPausedAsync((await workflow.GetAsync(taskId))!.ProjectId);
        await workflow.AnswerAsync(other.TaskId, other.QuestionId, HumanAnswer.Continue);

        await using var first = RepairHost();
        await using var second = RepairHost();
        await using var gate = new NpgsqlConnection(ConnectionString);
        await gate.OpenAsync();
        await using var transaction = await gate.BeginTransactionAsync();
        await using var command = new NpgsqlCommand("LOCK TABLE workflow.tasks IN EXCLUSIVE MODE", gate);
        await command.ExecuteNonQueryAsync();
        try
        {
            await Task.WhenAll(first.StartAsync(), second.StartAsync());
            try
            {
                // Both repair workers reached the same pending retry before either registered it.
                await WaitUntilAsync(async () => await CountAsync("""
                    SELECT count(*) FROM pg_locks WHERE relation = 'workflow.tasks'::regclass
                    AND database = (SELECT oid FROM pg_database WHERE datname = current_database())
                    AND mode = 'RowShareLock' AND NOT granted
                    """) >= 2);
            }
            finally { await transaction.RollbackAsync(); }
            await WaitForStatusAsync(WorkflowStatus.Verified);
        }
        finally { await Task.WhenAll(first.StopAsync(), second.StopAsync()); }

        var verified = (await workflow.GetAsync(taskId))!;
        attemptId = verified.LastAttemptId!.Value;
        Assert.Equal(WorkflowStatus.Ready, (await workflow.GetAsync(other.TaskId))!.Status);
        Assert.Equal(rejected, await GitAsync(directory, default, "rev-parse", "HEAD^"));
        Assert.Equal(verified.CandidateSha, await GitAsync(directory, default, "rev-parse", "HEAD"));
        Assert.Contains($"Repair commit {rejected}. Output mismatch.", WriterArguments());
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM execution.attempts"));
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM execution.cli_runs"));
        Assert.Equal(1, await CountAsync($"""
            SELECT count(*) FROM workflow.authorization_checks
            WHERE attempt_id = '{attemptId}' AND stage = 'Launch'
            """));
        Assert.Equal(1, await CountAsync($"""
            SELECT count(*) FROM execution.cli_runs r JOIN verification.reports v USING (attempt_id)
            WHERE r.attempt_id = '{attemptId}' AND r.starting_sha = '{rejected}' AND r.recovered_sha = '{verified.CandidateSha}'
            AND v.candidate_sha = r.recovered_sha AND v.verdict = 'Passed'
            """));
    }

    [PostgresFact]
    public async Task Automatic_repair_recovers_a_lost_registration_reply_and_uses_the_same_attempt()
    {
        await QueueRepairAsync();
        await ExecuteAsync("""
            ALTER TABLE workflow.continuations ADD CONSTRAINT lose_reply CHECK (number = 1 OR attempt_id IS NULL)
            """);
        await using var scope = services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        await provider.GetRequiredService<IContinuationDispatcher>().DispatchPendingAsync(default);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.attempts WHERE number = 2 AND outcome IS NULL"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM workflow.continuations WHERE number = 2 AND attempt_id IS NULL"));
        await ExecuteAsync("ALTER TABLE workflow.continuations DROP CONSTRAINT lose_reply");

        await using var host = RepairHost();
        await host.StartAsync();
        try { await WaitForStatusAsync(WorkflowStatus.Verified); }
        finally { await host.StopAsync(); }
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM execution.attempts"));
        Assert.Equal(1, await CountAsync("""
            SELECT count(*) FROM workflow.continuations w JOIN execution.attempts a ON a.request_id = w.request_id
            JOIN execution.cli_runs r ON r.attempt_id = a.id
            WHERE w.number = 2 AND w.attempt_id = a.id AND w.candidate_sha = r.recovered_sha
            """));
    }

    [PostgresFact]
    public async Task Automatic_repair_scan_waits_for_a_live_launch_then_pauses_an_abandoned_claim()
    {
        // Simulate the interval between committing Starting and persisting the process identity.
        await using var launcher = new NpgsqlConnection(ConnectionString);
        await launcher.OpenAsync();
        await using var claim = new NpgsqlCommand("""
            SELECT pg_advisory_lock(hashtextextended(@key, 0));
            INSERT INTO execution.cli_runs
                (attempt_id, repository_root, starting_sha, deadline, byte_offset, records, saw_success, capture_gap, state, recovery)
            VALUES (@id, @root, @sha, now() + interval '1 minute', 0, 0, false, false, 'Starting', 'Pending')
            """, launcher);
        claim.Parameters.AddWithValue("key", $"factory.launch.{attemptId:N}");
        claim.Parameters.AddWithValue("id", attemptId);
        claim.Parameters.AddWithValue("root", fixture.Repository.Root);
        claim.Parameters.AddWithValue("sha", fixture.BaseSha);
        await claim.ExecuteNonQueryAsync();

        await using var scope = services.CreateAsyncScope();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var scan = scope.ServiceProvider.GetRequiredService<ICliRehearsal>().RecoverPendingAsync(limit.Token);
        try
        {
            // SELECT FOR UPDATE changes xmax. Wait for two observations while the launch session lives.
            const string observation = "SELECT xmax::text::bigint FROM execution.attempts";
            await WaitUntilAsync(async () => await CountAsync(observation) != 0);
            var first = await CountAsync(observation);
            await WaitUntilAsync(async () => await CountAsync(observation) != first);
            Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.cli_runs WHERE state = 'Starting'"));
            Assert.Equal(0, await CountAsync("SELECT count(*) FROM infrastructure.event_log"));
        }
        finally
        {
            await launcher.CloseAsync();
            await scan;
        }
        Assert.False(Directory.Exists(Logs));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.cli_runs WHERE state = 'IdentityUncertain'"));
        Assert.Equal(WorkflowStatus.WaitingForHuman, (await DeliverAsync()).Status);
    }

    [PostgresFact]
    public async Task Automatic_repair_rechecks_a_reduced_limit_before_registration()
    {
        await QueueRepairAsync();
        await AssertLimitBlockedAsync("Registration");
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.attempts"));
    }

    [PostgresFact]
    public async Task Automatic_repair_rechecks_a_reduced_limit_after_registration()
    {
        await RegisterRepairAsync();
        await AssertLimitBlockedAsync("Launch");
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM execution.attempts"));
        Assert.False(Directory.Exists(Logs));
    }

    private async Task AssertLimitBlockedAsync(string stage)
    {
        await using var scope = services.CreateAsyncScope();
        var task = (await scope.ServiceProvider.GetRequiredService<ITaskWorkflow>().GetAsync(taskId))!;
        var version = await scope.ServiceProvider.GetRequiredService<IProjectRegistry>()
            .UpdateSettingsAsync(task.ProjectId, task.StartVersionId, new ProjectSettings(1));
        await using var host = RepairHost();
        await host.StartAsync();
        try { await WaitForStatusAsync(WorkflowStatus.Blocked); }
        finally { await host.StopAsync(); }
        Assert.Equal(1, await CountAsync($"""
            SELECT count(*) FROM workflow.authorization_checks
            WHERE stage = '{stage}' AND result = 'AttemptLimit' AND configuration_version_id = '{version.VersionId}'
            """));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.cli_runs"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM verification.reports"));
    }

    [PostgresFact]
    public async Task Automatic_repair_excludes_initial_work_and_retries_without_a_failed_candidate()
    {
        Assert.Throws<InvalidOperationException>(() => RepairHost(mock: true));
        Assert.Throws<InvalidOperationException>(() => RepairHost(recover: false));
        await using var scope = services.CreateAsyncScope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<IContinuationDispatcher>();
        await dispatcher.RunLocalRepairAsync(taskId, default);
        Assert.False(Directory.Exists(Logs));
        Signal("edits-only");
        await CompleteWriterAsync();
        Assert.Equal(WorkflowStatus.Ready, (await DeliverAsync()).Status);
        await dispatcher.RunLocalRepairAsync(taskId, default);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.attempts"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.cli_runs"));
    }
}
