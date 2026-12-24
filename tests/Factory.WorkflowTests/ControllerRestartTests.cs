using System.Diagnostics;
using System.Text.Json;
using Factory.Api;
using Factory.Infrastructure.Local;
using Factory.Module.Execution.Contracts;
using Factory.Module.Projects.Contracts;
using Factory.Module.Workflow.Contracts;
using Factory.Tests;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Factory.WorkflowTests;

public class ControllerRestartTests : PostgresScenario
{
    private const string Marker = "CHECKPOINT ";

    private static WebApplication BuildController(string connection, bool mock = false) =>
        FactoryHost.Build(["--Logging:LogLevel:Default=Warning", $"--Factory:EnableMockExecution={mock}",
            "--urls=http://127.0.0.1:0", $"--ConnectionStrings:Factory={connection}"]);

    // Entry point of the test executable only. No test routes or startup commands in the API.
    public static async Task Main(string[] args)
    {
        if (args is ["--kbd-response", var fixture])
        {
            Environment.ExitCode = await Kbd01Responses.WriteAsync(fixture);
            return;
        }
        if (args is ["--kbd-file", var path])
        {
            Environment.ExitCode = await Kbd01Responses.WriteAsync("file", path);
            return;
        }

        var connection = Environment.GetEnvironmentVariable("FACTORY_RESTART_DATABASE")
            ?? throw new InvalidOperationException("Run the restart test via the PostgreSQL rehearsal.");
        if (args is ["--kbd-verify", var root, var taskId])
        {
            await CandidateReviewTests.CheckKbdAsync(connection, new LocalRepository(root), Guid.Parse(taskId));
            return;
        }
        var quota = Environment.GetEnvironmentVariable("FACTORY_RESTART_SCENARIO") == "quota";
        await using var app = BuildController(connection, quota);
        await app.StartAsync();
        await using var scope = app.Services.CreateAsyncScope();
        var scenario = Environment.GetEnvironmentVariable("FACTORY_RESTART_SCENARIO");
        if (scenario is "cli" or "candidate" or "tool" or "push" or "draft")
        {
            var repository = new LocalRepository(Environment.GetEnvironmentVariable("FACTORY_FIXTURE_ROOT")!);
            var attemptId = Guid.Parse(Environment.GetEnvironmentVariable("FACTORY_FIXTURE_ATTEMPT")!);
            var cli = scope.ServiceProvider.GetRequiredService<ICliRehearsal>();
            var deadline = DateTimeOffset.UtcNow.AddMinutes(1);
            if (scenario == "draft")
                await cli.RunDraftAsync(attemptId, repository, deadline, default);
            else if (scenario == "push")
                await cli.RunPushAsync(attemptId, repository, deadline, default);
            else if (scenario == "tool")
                await cli.RunToolAsync(attemptId, repository, deadline, default);
            else if (scenario == "candidate")
                await cli.RunCandidateAsync(attemptId, repository, deadline, default);
            else
                await cli.RunAsync(attemptId, repository, deadline, default);
            return;
        }

        var projects = scope.ServiceProvider.GetRequiredService<IProjectRegistry>();
        var workflow = scope.ServiceProvider.GetRequiredService<ITaskWorkflow>();
        var project = await projects.RegisterAsync("Restart", new ProjectSettings(5, AllowSecondaryMockSubscription: quota));
        var pending = await workflow.StartPausedAsync(project.ProjectId);
        if (quota)
        {
            await workflow.AnswerAsync(pending.TaskId, pending.QuestionId, HumanAnswer.Continue);
            pending = await WaitForAsync(workflow, pending.TaskId, WorkflowStatus.WaitingForHuman);
        }
        Console.WriteLine(Marker + JsonSerializer.Serialize(pending));
        await Task.Delay(TimeSpan.FromSeconds(45)); // Bound the lifetime if the test host disappears.
    }

    [PostgresFact]
    public async Task Killing_the_controller_leaves_the_same_question_pending_in_a_new_process()
    {
        var pending = await StartAndKillAsync();
        await using var restarted = BuildController(ConnectionString);
        await restarted.StartAsync();
        await using var scope = restarted.Services.CreateAsyncScope();
        var workflow = scope.ServiceProvider.GetRequiredService<ITaskWorkflow>();
        Assert.Equal(WorkflowStatus.WaitingForHuman, pending.Status);
        Assert.Equal("Continue this task?", pending.Question);
        Assert.Equal(pending, await workflow.GetAsync(pending.TaskId));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM workflow.continuations"));
        Assert.Equal(AnswerResult.Applied,
            await workflow.AnswerAsync(pending.TaskId, pending.QuestionId, HumanAnswer.Continue));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM workflow.continuations"));
        await restarted.StopAsync();
    }

    private static async Task<TaskCheckpoint> WaitForAsync(ITaskWorkflow workflow, Guid id, WorkflowStatus status)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (true)
        {
            var task = await workflow.GetAsync(id, timeout.Token);
            if (task?.Status == status)
                return task;
            await Task.Delay(100, timeout.Token);
        }
    }

    [PostgresFact]
    public async Task Quota_survives_a_process_restart_and_two_switches_resume_once()
    {
        var quota = await StartAndKillAsync("quota");
        Assert.Equal(QuestionKind.Quota, quota.Kind);
        Assert.True(quota.CanSwitchProvider);
        Assert.NotNull(quota.LastAttemptId);
        await using var restarted = BuildController(ConnectionString, true);
        await restarted.StartAsync();
        await using var scope = restarted.Services.CreateAsyncScope();
        var workflow = scope.ServiceProvider.GetRequiredService<ITaskWorkflow>();
        Assert.Equal(quota, await workflow.GetAsync(quota.TaskId));
        await scope.ServiceProvider.GetRequiredService<IContinuationDispatcher>().DispatchPendingAsync(default);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.attempts"));
        Assert.Equal(AnswerResult.AnswerNotAllowed,
            await workflow.AnswerAsync(quota.TaskId, quota.QuestionId, HumanAnswer.Continue));

        async Task<AnswerResult> SwitchAsync()
        {
            await using var writer = restarted.Services.CreateAsyncScope();
            return await writer.ServiceProvider.GetRequiredService<ITaskWorkflow>()
                .AnswerAsync(quota.TaskId, quota.QuestionId, HumanAnswer.SwitchProvider);
        }

        var answers = await Task.WhenAll(SwitchAsync(), SwitchAsync());
        Assert.Contains(AnswerResult.Applied, answers);
        Assert.Contains(AnswerResult.AlreadyResolved, answers);
        var finished = await WaitForAsync(workflow, quota.TaskId, WorkflowStatus.MockCompleted);
        Assert.NotEqual(quota.LastAttemptId, finished.LastAttemptId);
        Assert.Equal(HumanAnswer.SwitchProvider, finished.Decision!.Answer);
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM workflow.continuations"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM workflow.human_decisions WHERE answer = 'Continue'"));
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM execution.attempts"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.attempts WHERE subscription = 'Secondary' AND number = 2"));
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM infrastructure.inbox"));
        await restarted.StopAsync();
    }

    private async Task<TaskCheckpoint> StartAndKillAsync(string scenario = "initial")
    {
        var start = new ProcessStartInfo("dotnet")
        {
            ArgumentList = { typeof(ControllerRestartTests).Assembly.Location },
            UseShellExecute = false,
            RedirectStandardOutput = true,
            CreateNoWindow = true
        };
        start.Environment["FACTORY_RESTART_DATABASE"] = ConnectionString;
        start.Environment["FACTORY_RESTART_SCENARIO"] = scenario;
        using var child = Process.Start(start)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            while (await child.StandardOutput.ReadLineAsync(timeout.Token) is { } line)
            {
                if (line.StartsWith(Marker, StringComparison.Ordinal))
                    return JsonSerializer.Deserialize<TaskCheckpoint>(line[Marker.Length..])!;
            }
            throw new InvalidOperationException("Controller exited before saving the question.");
        }
        finally
        {
            if (!child.HasExited)
                child.Kill();
            await child.WaitForExitAsync();
        }
    }
}
