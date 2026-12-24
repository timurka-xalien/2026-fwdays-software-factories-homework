using Factory.Module.Execution.Contracts;
using Factory.Module.Execution.Features.Cli;
using Factory.Module.Execution.Persistence;
using Xunit;

namespace Factory.WorkflowTests;

public class ToolJobTests
{
    [Fact]
    public async Task Only_the_delegated_fixture_remains_in_the_attempt()
    {
        using var fixture = new SyntheticRepository();
        await fixture.InitializeAsync();
        var run = new CliRun { AttemptId = Guid.NewGuid(), RepositoryRoot = fixture.Repository.Root,
            StartingSha = fixture.BaseSha, Deadline = DateTimeOffset.UtcNow.AddMinutes(1), Recovery = Reconciliation.ToolPending };
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using (var cli = ClaudeAdapter.Launch(fixture.Repository.Owner, run, MockBillingRoute.Subscription))
        {
            run.Pid = cli.Pid;
            (run.CreationFileTime, run.ImagePath) = cli.Identity();
            while (cli.ExitCode() == null)
                await Task.Delay(50, limit.Token);
            Assert.Equal(4, cli.ExitCode());
        }

        ClaudeAdapter.ReadOutput(run, final: true);
        Assert.False(run.CaptureGap);
        Assert.NotNull(run.ToolPid);
        using var tool = CliProcess.Open(run.ToolPid.Value);
        Assert.NotNull(tool);
        var states = new HashSet<CliState>();
        try
        {
            if (tool is WindowsAgent windows)
            {
                using var job = WindowsJob.Open(run.AttemptId);
                Assert.NotNull(job);
                Assert.True(windows.BelongsTo(job));
                Assert.Equal(1u, WindowsJob.ActiveProcesses(job));
                using var other = WindowsJob.Create(Guid.NewGuid());
                Assert.False(windows.BelongsTo(other));
            }
            else
            {
                Assert.Equal(run.Pid, LinuxSession.Read(tool.Pid).Session);
                Assert.False(LinuxSession.ConfirmedEmpty(run));
                var scope = Path.Combine(run.DirectoryPath, "linux-scope");
                var original = File.ReadAllText(scope);
                File.WriteAllText(scope, "different namespace");
                Assert.Equal(CliState.ToolUncertain, CliRehearsal.ObserveTool(run));
                File.WriteAllText(scope, original);
            }
            Assert.Equal(CliState.WaitingForTool, CliRehearsal.ObserveTool(run));
            Assert.Equal(run.ToolCreationFileTime, tool.Identity().Created);
            Assert.Equal(ClaudeAdapter.Image, tool.Identity().Image, ignoreCase: true);
            // The CLI may still have a PID even though its executable path can no longer be queried.
            CliProcess? parent = null;
            run.State = CliState.Running;
            try
            {
                CliRehearsal.Observe(run, ref parent);
                Assert.True(run.State is CliState.NonzeroExit or CliState.ExitUnknown);
            }
            finally { parent?.Dispose(); }
        }
        finally
        {
            File.WriteAllText(Path.Combine(fixture.Repository.Owner, "finish-tool"), "");
            while (!tool.WaitForExit(0))
            {
                states.Add(CliRehearsal.ObserveTool(run));
                await Task.Delay(1, limit.Token);
            }
        }
        if (OperatingSystem.IsWindows())
            Assert.Equal(0, tool.ExitCode());
        Assert.True(File.Exists(Path.Combine(fixture.Repository.Owner, "Message.cs")));
        Assert.Equal(CliState.ToolExited, CliRehearsal.ObserveTool(run));
        Assert.DoesNotContain(CliState.ToolUncertain, states);
    }
}
