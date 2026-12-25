using System.Diagnostics;
using System.Text.Json;
using Factory.Infrastructure.Persistence;
using Factory.Module.Execution;
using Factory.Module.Execution.Contracts;
using Factory.Module.Projects;
using Factory.Module.Projects.Contracts;
using Factory.Tests;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Factory.Infrastructure.Local.LocalRepository;

namespace Factory.WorkflowTests;

// The run of an agent on a task, with the stand-in behaving as Claude Code. No model is called.
public class AgentRunTests : PostgresScenario
{
    private readonly SyntheticRepository fixture = new();
    private ServiceProvider controller = null!;

    private static string StandIn => Path.Combine(AppContext.BaseDirectory,
        OperatingSystem.IsWindows() ? "Factory.ClaudeStandIn.exe" : "Factory.ClaudeStandIn");
    private string Data => Path.Combine(fixture.Repository.Root, "data");
    private string Source => fixture.Repository.Owner;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await fixture.InitializeAsync();
        controller = StartController();
    }

    public override async Task DisposeAsync()
    {
        // A failed test must not leave agents holding the fixture's files.
        if (controller != null)
        {
            foreach (var runId in await CallAsync(r => r.ListActiveAsync()))
            {
                await CallAsync(r => r.RequestStopAsync(runId));
                await CallAsync(r => r.FollowAsync(runId));
            }
            await controller.DisposeAsync();
        }
        fixture.Dispose();
        await base.DisposeAsync();
    }

    [PostgresFact]
    public async Task A_one_file_change_arrives_as_a_commit()
    {
        var seen = new List<string>();
        var request = Request("write hello.txt hi\ncommit Add a greeting");
        await StartAsync(request);
        var report = await CallAsync(r => r.FollowAsync(request.RunId, seen.Add));

        Assert.Equal(AgentRunState.Finished, report.State);
        Assert.Empty(report.Problems);
        Assert.Equal(fixture.BaseSha, report.StartingSha);
        Assert.Equal("hi", await GitAsync(report.CandidateRepository, default, "show", $"{report.CommitSha}:hello.txt"));
        Assert.Equal(("haiku", 0.0123m, 60L, 40L, 2, 0),
            (report.Model, report.CostUsd!.Value, report.InputTokens!.Value, report.OutputTokens!.Value,
                report.Turns!.Value, report.ExitCode!.Value));
        Assert.Empty(report.Extensions);
        Assert.Equal(["write hi", "commit Add a greeting"], seen.Select(line => line.Replace("hello.txt ", "")));

        // The source is untouched, and the agent's clone has no way back to it.
        Assert.Equal(fixture.BaseSha, await GitAsync(Source, default, "rev-parse", "HEAD"));
        Assert.Equal("refs/heads/main", await GitAsync(Source, default, "for-each-ref", "--format=%(refname)"));
        Assert.Equal("", await GitAsync(Path.Combine(report.RunDirectory, "work"), default, "remote"));

        var errors = await File.ReadAllLinesAsync(Path.Combine(report.RunDirectory, "stderr"));
        var arguments = JsonSerializer.Deserialize<string[]>(errors[0]["args ".Length..])!;
        foreach (var expected in new[] { "bypassPermissions", "--strict-mcp-config", "project", "haiku" })
            Assert.Contains(expected, arguments);
        var environment = JsonSerializer.Deserialize<string[]>(errors[1]["environment ".Length..])!;
        Assert.DoesNotContain("ANTHROPIC_API_KEY", environment);
        Assert.DoesNotContain(environment, name => name.StartsWith("ConnectionStrings", StringComparison.Ordinal));
        Assert.Contains("ENABLE_CLAUDEAI_MCP_SERVERS", environment);
    }

    [PostgresFact]
    public async Task Work_left_behind_is_reported_and_a_commit_is_still_kept()
    {
        var nothing = await RunAsync(Request("write a.txt x"));
        Assert.Equal(AgentRunState.Unfinished, nothing.State);
        Assert.Equal(["No new commit.", "Untracked: a.txt"], nothing.Problems);
        Assert.Null(nothing.CommitSha);

        var partial = await RunAsync(Request("write b.txt x\ncommit b\nwrite note.txt changed\nwrite left.txt x"));
        Assert.Equal(AgentRunState.Unfinished, partial.State);
        Assert.Equal(["Not committed: note.txt", "Untracked: left.txt"], partial.Problems);
        Assert.NotNull(partial.CommitSha);

        var stashed = await RunAsync(Request("write c.txt x\ncommit c\nwrite d.txt x\nstash"));
        Assert.Equal(["Stashed changes: 1."], stashed.Problems);

        var elsewhere = await RunAsync(Request("git checkout -q -b other\nwrite e.txt x\ncommit e"));
        Assert.Equal(["The clone is no longer on the task's branch."], elsewhere.Problems);
    }

    [PostgresFact]
    public async Task What_setup_changed_is_not_blamed_on_the_agent()
    {
        var report = await RunAsync(Request("write hello.txt hi\ngit add hello.txt\ngit commit -q -m hello",
            setup: "echo built> generated.txt"));

        Assert.Equal(AgentRunState.Finished, report.State);
        Assert.True(File.Exists(Path.Combine(report.RunDirectory, "work", "generated.txt")));
    }

    [PostgresFact]
    public async Task A_long_line_of_output_does_not_disturb_the_run()
    {
        var report = await RunAsync(Request("large 3000000\nwrite x.txt y\ncommit x"));

        Assert.Equal(AgentRunState.Finished, report.State);
    }

    [PostgresFact]
    public async Task An_error_or_a_crash_fails_the_run()
    {
        var error = await RunAsync(Request("write a.txt x\ncommit a\nfail"));
        Assert.Equal(AgentRunState.Failed, error.State);
        Assert.Contains("API Error: scripted", error.Problems[0]);
        Assert.Equal(0.0123m, error.CostUsd);
        Assert.NotNull(error.CommitSha);

        var crash = await RunAsync(Request("crash"));
        Assert.Equal(AgentRunState.Failed, crash.State);
        Assert.Contains("code 3", crash.Problems[0]);
    }

    [PostgresFact]
    public async Task A_failed_setup_starts_no_agent_and_a_repeated_request_starts_nothing()
    {
        var request = Request("write a.txt x", setup: "exit 7");
        var report = await RunAsync(request);

        Assert.Equal(AgentRunState.Failed, report.State);
        Assert.Contains("code 7", Assert.Single(report.Problems));
        Assert.False(File.Exists(Path.Combine(report.RunDirectory, "stdout")));
        Assert.Equal(AgentRunState.Failed, (await StartAsync(request)).State);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.agent_runs"));
    }

    [PostgresFact]
    public async Task Stop_ends_a_running_agent_and_what_it_started()
    {
        var request = Request("spawn detached\nwait 60000");
        Assert.Equal(AgentRunState.Running, (await StartAsync(request)).State);
        var child = await ChildAsync(request.RunId);

        Assert.True(await CallAsync(r => r.RequestStopAsync(request.RunId)));
        var report = await CallAsync(r => r.FollowAsync(request.RunId));

        Assert.Equal(AgentRunState.Stopped, report.State);
        Assert.Contains("Stopped on request.", report.Problems);
        await AssertEndedAsync(child);
        Assert.False(await CallAsync(r => r.RequestStopAsync(request.RunId)));
    }

    [PostgresFact]
    public async Task The_time_limit_ends_an_agent_even_if_it_passed_while_no_controller_ran()
    {
        var request = Request("spawn\nwait 60000", limit: TimeSpan.FromSeconds(4));
        await StartAsync(request);
        var child = await ChildAsync(request.RunId);
        await controller.DisposeAsync();
        await Task.Delay(TimeSpan.FromSeconds(5));
        controller = StartController();

        var report = await CallAsync(r => r.FollowAsync(request.RunId));

        Assert.Equal(AgentRunState.TimedOut, report.State);
        await AssertEndedAsync(child);
    }

    [PostgresFact]
    public async Task An_agent_that_finished_while_no_controller_ran_is_still_recorded()
    {
        var request = Request("write a.txt x\ncommit a");
        await StartAsync(request);
        await controller.DisposeAsync();
        await Task.Delay(TimeSpan.FromSeconds(5));
        controller = StartController();

        var report = await CallAsync(r => r.FollowAsync(request.RunId));

        Assert.Equal(AgentRunState.Finished, report.State);
        Assert.Equal(0.0123m, report.CostUsd);
    }

    [PostgresFact]
    public async Task The_agent_keeps_running_when_the_controller_that_started_it_is_killed()
    {
        Guid projectId;
        await using (var scope = controller.CreateAsyncScope())
            projectId = (await scope.ServiceProvider.GetRequiredService<IProjectRegistry>().RegisterAsync("agent",
                new ProjectSettings(3, Verification: VerificationProfile.ProjectCommandsV1,
                    Source: new ProjectSource(Source, "main", null, ["exit 0"]),
                    Agent: new AgentSettings(Model: "haiku", TimeLimitMinutes: 2)))).ProjectId;
        var task = Path.Combine(fixture.Repository.Root, "task.txt");
        await File.WriteAllTextAsync(task, "wait 4000\nwrite a.txt x\ncommit a");

        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var argument in new[] { typeof(Factory.Api.FactoryHost).Assembly.Location, "run",
                     projectId.ToString(), task })
            start.ArgumentList.Add(argument);
        start.Environment["ConnectionStrings__Factory"] = ConnectionString;
        start.Environment["Factory__DataDirectory"] = Data;
        start.Environment["Factory__ClaudeCodeExecutable"] = StandIn;
        using var command = Process.Start(start)!;
        Guid runId;
        using (var limit = new CancellationTokenSource(TimeSpan.FromMinutes(1)))
        {
            runId = Guid.Parse((await command.StandardError.ReadLineAsync(limit.Token))!["Run ".Length..]);
            // The first line of activity shows that the agent is running.
            Assert.Equal("wait 4000", await command.StandardError.ReadLineAsync(limit.Token));
        }
        command.Kill(); // The command only, not the processes it started.
        await command.WaitForExitAsync();

        Assert.Equal(AgentRunState.Running, (await CallAsync(r => r.GetAsync(runId)))!.State);
        var report = await CallAsync(r => r.FollowAsync(runId));
        Assert.Equal(AgentRunState.Finished, report.State);
        Assert.NotNull(report.CommitSha);
    }

    private ServiceProvider StartController() => new ServiceCollection()
        .AddInfrastructure(ConnectionString).AddProjects(ConnectionString)
        .AddExecution(ConnectionString, new AgentExecutables(ClaudeCode: StandIn))
        .BuildServiceProvider(validateScopes: true);

    private AgentRunRequest Request(string task, string? setup = null, TimeSpan? limit = null) => new(Guid.NewGuid(),
        Guid.NewGuid(), Guid.NewGuid(), "claude-code", "haiku", AgentBilling.Subscription,
        limit ?? TimeSpan.FromMinutes(2), Source, "main", setup, TimeSpan.FromMinutes(1), task, Data);

    private async Task<T> CallAsync<T>(Func<IAgentRuns, Task<T>> call)
    {
        await using var scope = controller.CreateAsyncScope();
        return await call(scope.ServiceProvider.GetRequiredService<IAgentRuns>());
    }

    private Task<AgentRunReport> StartAsync(AgentRunRequest request) => CallAsync(r => r.StartAsync(request));

    private async Task<AgentRunReport> RunAsync(AgentRunRequest request)
    {
        await StartAsync(request);
        return await CallAsync(r => r.FollowAsync(request.RunId));
    }

    // The stand-in writes the ID of the program it starts to its error output.
    private async Task<int> ChildAsync(Guid runId)
    {
        var path = Path.Combine(Data, "runs", runId.ToString("N"), "stderr");
        for (var wait = 0; wait < 300; wait++)
        {
            if (File.Exists(path))
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(file);
                // The text after the last line break may still be being written.
                var line = (await reader.ReadToEndAsync()).Split('\n').SkipLast(1)
                    .FirstOrDefault(l => l.StartsWith("child ", StringComparison.Ordinal));
                if (line != null)
                    return int.Parse(line["child ".Length..].Trim());
            }
            await Task.Delay(100);
        }
        throw new TimeoutException("The stand-in started no program.");
    }

    private static async Task AssertEndedAsync(int pid)
    {
        for (var wait = 0; wait < 100 && IsRunning(pid); wait++)
            await Task.Delay(100);
        Assert.False(IsRunning(pid));

        static bool IsRunning(int pid)
        {
            if (OperatingSystem.IsLinux())
            {
                // A killed orphan can stay as a zombie until its new parent collects it.
                try { return File.ReadAllText($"/proc/{pid}/stat") is var stat && stat[stat.LastIndexOf(')') + 2] != 'Z'; }
                catch (IOException) { return false; }
            }
            try
            {
                using var process = Process.GetProcessById(pid);
                return !process.HasExited;
            }
            catch (ArgumentException) { return false; }
        }
    }
}
