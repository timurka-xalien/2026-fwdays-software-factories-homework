using System.Diagnostics;
using Factory.Infrastructure.Local;
using Factory.Module.Execution.Contracts;
using Factory.Module.Execution.Persistence;
using Factory.Module.Workflow.Contracts;
using Factory.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Factory.WorkflowTests;

public partial class CliRehearsalTests
{
    private async Task<Process> LeaveWriterAsync()
    {
        using var cli = await KillControllerAsync("tool");
        var writer = Process.GetProcessById((int)await CountAsync("SELECT tool_pid::bigint FROM execution.cli_runs"));
        try
        {
            await WaitUntilAsync(() => Task.FromResult(File.Exists(Path.Combine(directory, "tool-ready"))));
            await ReleaseAsync(cli);
            if (OperatingSystem.IsWindows())
                Assert.Equal(4, cli.ExitCode);
            Assert.False(writer.HasExited);
            return writer;
        }
        catch
        {
            await FinishWriterAsync(writer);
            writer.Dispose();
            throw;
        }
    }

    private async Task FinishWriterAsync(Process writer)
    {
        Signal("finish-tool");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await writer.WaitForExitAsync(limit.Token);
    }

    [PostgresFact]
    public async Task Surviving_tool_keeps_the_checkout_until_its_late_commit_across_two_restarts()
    {
        using var writer = await LeaveWriterAsync();
        try
        {
            await using var scope = services.CreateAsyncScope();
            var provider = scope.ServiceProvider;
            var cli = provider.GetRequiredService<ICliRehearsal>();
            using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            var monitoring = cli.RecoverPendingAsync(shutdown.Token);
            await WaitUntilAsync(async () => monitoring.IsCompleted ||
                await CountAsync("SELECT count(*) FROM execution.cli_runs WHERE state = 'WaitingForTool'") == 1);
            Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.cli_runs WHERE state = 'WaitingForTool'"));
            shutdown.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => monitoring);

            await RunAsync();
            await provider.GetRequiredService<IMockAttemptProcessor>().RunPendingAsync(default);
            Assert.Equal(WorkflowStatus.AwaitingOutcome, (await DeliverAsync()).Status);
            Assert.Equal(0, await CountAsync("SELECT count(*) FROM infrastructure.event_log"));
            Assert.Equal(1, await CountAsync("SELECT count(*) FROM workflow.continuations"));
            Assert.Equal(0, await CountAsync("SELECT count(*) FROM verification.reports"));
            Assert.False(writer.HasExited);

            var first = RecoverAsync();
            var second = RecoverAsync();
            await FinishWriterAsync(writer);
            await Task.WhenAll(first, second);
            if (OperatingSystem.IsWindows())
                Assert.Equal(0, writer.ExitCode);
            var sha = await LocalRepository.GitAsync(directory, default, "rev-parse", "HEAD");
            Assert.NotEqual(fixture.BaseSha, sha);
            var db = provider.GetRequiredService<ExecutionDbContext>();
            var finished = await db.CliRuns.AsNoTracking().SingleAsync();
            Assert.Equal(CliState.ToolExited, finished.State);
            Assert.Equal(writer.Id, finished.ToolPid);
            Assert.Equal(Reconciliation.Candidate, finished.Recovery);
            Assert.Equal(sha, finished.RecoveredSha);
            Assert.Equal(1, await CountAsync("SELECT count(*) FROM infrastructure.event_log"));
            var pending = await DeliverAsync();
            Assert.Equal(WorkflowStatus.AwaitingVerification, pending.Status);
            Assert.Equal(sha, pending.CandidateSha);
            await CheckRecoveredAsync();
            Assert.Equal(WorkflowStatus.Verified, (await DeliverAsync()).Status);
            Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.attempts"));
        }
        finally { await FinishWriterAsync(writer); }
    }

    [PostgresFact]
    public async Task A_verified_tool_past_the_original_deadline_is_stopped_before_retry()
    {
        using var writer = await LeaveWriterAsync();
        try
        {
            await ExecuteAsync("UPDATE execution.cli_runs SET deadline = now() - interval '1 minute'");
            await RecoverAsync();
            await WaitUntilAsync(() => Task.FromResult(writer.HasExited));
            Assert.Equal(1, await CountAsync("""
                SELECT count(*) FROM execution.cli_runs WHERE state = 'ToolTimedOut' AND recovery = 'NoCommit'
                """));
            Assert.Equal(WorkflowStatus.Ready, (await DeliverAsync()).Status);
            Assert.Equal(2, await CountAsync("SELECT count(*) FROM workflow.continuations"));
            Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.attempts"));
        }
        finally { await FinishWriterAsync(writer); }
    }

    [PostgresFact]
    public async Task Tool_identity_mismatch_never_stops_the_writer_or_releases_the_checkout()
    {
        using var writer = await LeaveWriterAsync();
        try
        {
            await ExecuteAsync("""
                UPDATE execution.cli_runs SET deadline = now(), tool_creation_file_time = tool_creation_file_time + 1
                """);
            await AssertPausedAsync("ToolUncertain");
            Assert.False(writer.HasExited);
            Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.cli_runs WHERE recovery = 'Uncertain'"));
        }
        finally { await FinishWriterAsync(writer); }
    }
}
