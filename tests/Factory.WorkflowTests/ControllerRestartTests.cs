using System.Diagnostics;
using System.Text.Json;
using Factory.Api;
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

    private static WebApplication BuildController(string connection) =>
        FactoryHost.Build(["--urls=http://127.0.0.1:0", $"--ConnectionStrings:Factory={connection}"]);

    // Entry point of the test executable only. No test routes or startup commands in the API.
    public static async Task Main()
    {
        var connection = Environment.GetEnvironmentVariable("FACTORY_RESTART_DATABASE")
            ?? throw new InvalidOperationException("Run the restart test via the PostgreSQL rehearsal.");
        await using var app = BuildController(connection);
        await app.StartAsync();
        await using var scope = app.Services.CreateAsyncScope();
        var projects = scope.ServiceProvider.GetRequiredService<IProjectRegistry>();
        var workflow = scope.ServiceProvider.GetRequiredService<ITaskWorkflow>();
        var project = await projects.RegisterAsync("Restart", new ProjectSettings(5));
        var pending = await workflow.StartPausedAsync(project.ProjectId);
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

    private async Task<TaskCheckpoint> StartAndKillAsync()
    {
        var start = new ProcessStartInfo("dotnet")
        {
            ArgumentList = { typeof(ControllerRestartTests).Assembly.Location },
            UseShellExecute = false,
            RedirectStandardOutput = true,
            CreateNoWindow = true
        };
        start.Environment["FACTORY_RESTART_DATABASE"] = ConnectionString;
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
