using System.Diagnostics;
using Factory.Api;
using Factory.Infrastructure.Messaging;
using Factory.Infrastructure.Persistence;
using Factory.Module.Execution;
using Factory.Module.Execution.Contracts;
using Factory.Module.Projects;
using Factory.Module.Projects.Contracts;
using Factory.Module.Verification;
using Factory.Module.Workflow;
using Factory.Module.Workflow.Contracts;
using Factory.Tests;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Factory.WorkflowTests;

public partial class CliRehearsalTests : PostgresScenario
{
    private readonly SyntheticRepository fixture = new();
    private ServiceProvider services = null!;
    private string directory = null!;
    private Guid taskId, attemptId;
    private string Logs => Path.Combine(fixture.Repository.Root, "attempts", attemptId.ToString("N"));

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await fixture.InitializeAsync();
        services = new ServiceCollection().AddInfrastructure(ConnectionString).AddProjects(ConnectionString)
            .AddExecution(ConnectionString).AddVerification(ConnectionString).AddWorkflow(ConnectionString)
            .BuildServiceProvider(validateScopes: true);
        await using var scope = services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        var project = await provider.GetRequiredService<IProjectRegistry>()
            .RegisterAsync("CLI rehearsal", new ProjectSettings(2, AllowSecondaryMockSubscription: true));
        var workflow = provider.GetRequiredService<ITaskWorkflow>();
        var task = await workflow.StartPausedAsync(project.ProjectId);
        taskId = task.TaskId;
        await workflow.AnswerAsync(taskId, task.QuestionId, HumanAnswer.Continue);
        await provider.GetRequiredService<IContinuationDispatcher>().DispatchPendingAsync(default);
        attemptId = (await workflow.GetAsync(taskId))!.LastAttemptId!.Value;
        directory = await provider.GetRequiredService<IImplementationWorkspace>()
            .OpenAsync(fixture.Repository, taskId, fixture.BaseSha);
    }

    public override async Task DisposeAsync()
    {
        if (services != null)
            await services.DisposeAsync();
        fixture.Dispose();
        await base.DisposeAsync();
    }

    private static string ReadLog(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(file);
        return reader.ReadToEnd();
    }

    private void Signal(string name) => SyntheticRepository.Write(directory, name, "");

    private async Task RunAsync()
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ICliRehearsal>()
            .RunAsync(attemptId, fixture.Repository, DateTimeOffset.UtcNow.AddMinutes(1), default);
    }

    private async Task RecoverAsync()
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ICliRehearsal>().RecoverPendingAsync(default);
    }

    private async Task<TaskCheckpoint> DeliverAsync()
    {
        await using var scope = services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        await provider.GetRequiredService<IOutboxDispatcher>().DispatchPendingAsync(default);
        return (await provider.GetRequiredService<ITaskWorkflow>().GetAsync(taskId))!;
    }

    private async Task AssertPausedAsync(string state)
    {
        await RecoverAsync();
        await RunAsync();
        var task = await DeliverAsync();
        Assert.Equal(WorkflowStatus.WaitingForHuman, task.Status);
        Assert.Equal(QuestionKind.Recovery, task.Kind);
        Assert.False(task.CanSwitchProvider);
        await using var scope = services.CreateAsyncScope();
        var workflow = scope.ServiceProvider.GetRequiredService<ITaskWorkflow>();
        foreach (var answer in new[] { HumanAnswer.Continue, HumanAnswer.SwitchProvider, HumanAnswer.WaitForReset })
            Assert.Equal(AnswerResult.AnswerNotAllowed, await workflow.AnswerAsync(taskId, task.QuestionId, answer));
        Assert.Equal(1, await CountAsync($"SELECT count(*) FROM execution.cli_runs WHERE state = '{state}'"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.attempts WHERE outcome = 'Interrupted'"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM workflow.continuations"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM infrastructure.event_log"));
        Assert.Equal(AnswerResult.Applied, await workflow.AnswerAsync(taskId, task.QuestionId, HumanAnswer.Stop));
        Assert.Equal(WorkflowStatus.Stopped, (await workflow.GetAsync(taskId))!.Status);
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition, int timeoutSeconds = 18)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
        while (!await condition())
            await Task.Delay(75, limit.Token);
    }

    private async Task<Process> KillControllerAsync(string scenario = "cli")
    {
        Signal("hold");
        var start = new ProcessStartInfo("dotnet")
        {
            ArgumentList = { typeof(ControllerRestartTests).Assembly.Location },
            UseShellExecute = false, CreateNoWindow = true
        };
        start.Environment["FACTORY_RESTART_DATABASE"] = ConnectionString;
        start.Environment["FACTORY_RESTART_SCENARIO"] = scenario;
        start.Environment["FACTORY_FIXTURE_ROOT"] = fixture.Repository.Root;
        start.Environment["FACTORY_FIXTURE_ATTEMPT"] = attemptId.ToString();
        using var controller = Process.Start(start)!;
        try
        {
            // This wait includes cold host startup and EF initialization before the attempt clock starts.
            await WaitUntilAsync(async () => controller.HasExited ||
                await CountAsync($"SELECT count(*) FROM execution.cli_runs WHERE attempt_id = '{attemptId}' AND records = 1 AND state = 'Running'") == 1,
                timeoutSeconds: 60);
            Assert.False(controller.HasExited, "Stand-in did not reach the midpoint.");
            var pid = await CountAsync($"SELECT pid::bigint FROM execution.cli_runs WHERE attempt_id = '{attemptId}'");
            var agent = Process.GetProcessById((int)pid);
            controller.Kill();
            await controller.WaitForExitAsync();
            return agent;
        }
        finally
        {
            if (!controller.HasExited)
            {
                controller.Kill();
                await controller.WaitForExitAsync();
            }
        }
    }

    private async Task ReleaseAsync(Process agent)
    {
        Signal("release");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await agent.WaitForExitAsync(limit.Token);
    }

    [PostgresFact]
    public async Task Writes_during_downtime_resume_from_last_complete_record_without_relaunch()
    {
        using var agent = await KillControllerAsync();
        try
        {
            var stdout = Path.Combine(Logs, "stdout");
            Assert.EndsWith("part", ReadLog(stdout));
            Assert.Contains("Synthetic diagnostic", ReadLog(Path.Combine(Logs, "stderr")));
            Assert.Contains("stream-json", ReadLog(Path.Combine(Logs, "request.json")));
            Signal("next");
            await WaitUntilAsync(() => Task.FromResult(ReadLog(stdout).Contains("partial")));
            Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.cli_runs WHERE records = 1"));

            await using var scope = services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IMockAttemptProcessor>().RunPendingAsync(default);
            await RunAsync();
            Assert.Equal(0, await CountAsync("SELECT count(*) FROM infrastructure.event_log"));
            await using var restarted = FactoryHost.Build(["--Logging:LogLevel:Default=Warning",
                "--Factory:EnableCliRehearsalRecovery=true", "--Factory:EnableMockExecution=false",
                "--urls=http://127.0.0.1:0", $"--ConnectionStrings:Factory={ConnectionString}"]);
            await restarted.StartAsync();
            await WaitUntilAsync(async () => await CountAsync(
                "SELECT count(*) FROM execution.cli_runs WHERE records = 2 AND state = 'Running'") == 1);
            await ReleaseAsync(agent);
            if (OperatingSystem.IsLinux())
            {
                // A new controller can observe exit via pidfd but cannot reap another process's child.
                await WaitUntilAsync(async () => await CountAsync("""
                    SELECT count(*) FROM execution.cli_runs WHERE records = 3 AND saw_success
                      AND exit_code IS NULL AND state = 'ExitUnknown'
                    """) == 1);
                await restarted.StopAsync();
                await AssertPausedAsync("ExitUnknown");
                return;
            }
            await WaitUntilAsync(async () => await CountAsync(
                "SELECT count(*) FROM execution.cli_runs WHERE state = 'Completed'") == 1);
            await restarted.StopAsync();
            await RecoverAsync();
            Assert.Equal(WorkflowStatus.MockCompleted, (await DeliverAsync()).Status);
            Assert.Equal(1, await CountAsync($"""
                SELECT count(*) FROM execution.cli_runs WHERE pid = {agent.Id} AND records = 3
                  AND byte_offset = {new FileInfo(stdout).Length} AND exit_code = 0 AND state = 'Completed'
                """));
            Assert.Equal(1, await CountAsync("SELECT count(*) FROM infrastructure.event_log"));
            Assert.Equal(0, await CountAsync("SELECT count(*) FROM verification.reports"));
        }
        finally { await ReleaseAsync(agent); }
    }

    [PostgresFact]
    public async Task Overdue_matching_process_is_stopped_on_recovery()
    {
        using var agent = await KillControllerAsync();
        try
        {
            await ExecuteAsync("UPDATE execution.cli_runs SET deadline = now() - interval '1 minute'");
            await RecoverAsync();
            await WaitUntilAsync(() => Task.FromResult(agent.HasExited));
            await AssertPausedAsync("TimedOut");
        }
        finally { await ReleaseAsync(agent); }
    }

    [PostgresFact]
    public async Task One_tick_identity_mismatch_protects_the_process_even_after_deadline()
    {
        using var agent = await KillControllerAsync();
        try
        {
            await ExecuteAsync("UPDATE execution.cli_runs SET deadline = now(), creation_file_time = creation_file_time + 1");
            await RecoverAsync();
            await AssertPausedAsync("IdentityUncertain");
            Assert.False(agent.HasExited);
        }
        finally { await ReleaseAsync(agent); }
    }

    [PostgresFact]
    public async Task Wrong_image_path_protects_the_process_after_deadline()
    {
        using var agent = await KillControllerAsync();
        try
        {
            await ExecuteAsync("UPDATE execution.cli_runs SET deadline = now(), image_path = 'other.exe'");
            await AssertPausedAsync("IdentityUncertain");
            Assert.False(agent.HasExited);
        }
        finally { await ReleaseAsync(agent); }
    }

    [PostgresFact]
    public async Task Lost_exit_status_is_not_a_timeout_or_a_success_even_with_a_complete_result()
    {
        using var agent = await KillControllerAsync();
        await ReleaseAsync(agent);
        // Force a missing PID regardless of any handles retained by the test runner.
        await ExecuteAsync("UPDATE execution.cli_runs SET deadline = now(), pid = 2147483647");
        await AssertPausedAsync("ExitUnknown");
        Assert.Equal(1, await CountAsync(
            "SELECT count(*) FROM execution.cli_runs WHERE saw_success AND exit_code IS NULL AND records = 3"));
    }

    [PostgresFact]
    public async Task Crash_before_identity_commit_never_launches_a_replacement()
    {
        using var agent = await KillControllerAsync();
        try
        {
            await ExecuteAsync("""
                UPDATE execution.cli_runs SET state = 'Starting', pid = NULL, image_path = NULL,
                    creation_file_time = NULL, records = 0, byte_offset = 0
                """);
            await AssertPausedAsync("IdentityUncertain");
            Assert.False(agent.HasExited);
        }
        finally { await ReleaseAsync(agent); }
    }

    [PostgresFact]
    public async Task Final_JSON_without_a_newline_cannot_report_success()
    {
        Signal("torn");
        await RunAsync();
        await AssertPausedAsync("InvalidOutput");
        Assert.Equal(1, await CountAsync("""
            SELECT count(*) FROM execution.cli_runs WHERE records = 2 AND capture_gap AND exit_code = 0
            """));
    }

    [PostgresFact]
    public async Task A_success_record_cannot_override_a_nonzero_exit()
    {
        Signal("fail");
        await RunAsync();
        await AssertPausedAsync("NonzeroExit");
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.cli_runs WHERE saw_success AND exit_code = 1"));
    }
}
