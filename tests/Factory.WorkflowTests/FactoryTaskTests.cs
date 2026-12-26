using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Factory.Api;
using Factory.Module.Execution.Contracts;
using Factory.Module.Workflow.Contracts;
using Factory.Tests;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;
using static Factory.Infrastructure.Local.LocalRepository;

namespace Factory.WorkflowTests;

// The whole loop through the HTTP API, with the real workers and checks. The stand-in plays the agent.
public partial class FactoryTaskTests : PostgresScenario
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    // Fails, and says where, when a committed app.txt holds "broken". Passes on the unchanged project.
    private const string Check = "git grep -n broken -- app.txt && exit 1 || exit 0";

    private readonly SyntheticRepository fixture = new();
    private WebApplication? controller;
    private HttpClient http = null!;

    private string Data => Path.Combine(fixture.Repository.Root, "data");
    private string Source => fixture.Repository.Owner;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await fixture.InitializeAsync();
        await StartControllerAsync();
    }

    public override async Task DisposeAsync()
    {
        // A failed test must not leave agents holding the fixture's files.
        if (controller != null)
        {
            foreach (var task in await ListAsync())
                await http.PostAsJsonAsync($"tasks/{task.TaskId}/cancel", new { });
            await Task.Delay(1500);
            await StopControllerAsync();
        }
        fixture.Dispose();
        await base.DisposeAsync();
    }

    [PostgresFact]
    public async Task A_failed_check_goes_back_to_an_agent_until_the_commit_passes()
    {
        var project = await ProjectAsync();
        var taskId = await TaskAsync(project, """
            first: write app.txt broken
            retry: git rm -q app.txt
            retry: write done.txt исправлено
            commit work
            """);

        var task = await WaitAsync(taskId, t => t.Stage == TaskStage.Done);

        Assert.Equal(TaskState.Active, task.State);
        Assert.Equal(["Failed", "Passed"], task.Attempts.Select(a => a.Verdict));
        Assert.All(task.Attempts, a => Assert.Equal("Finished", a.RunState));
        Assert.Equal(fixture.BaseSha, task.BaseSha);
        Assert.Equal(task.Attempts[1].CommitSha, task.CommitSha);
        Assert.NotEqual(task.Attempts[0].CommitSha, task.CommitSha);
        // The second attempt built on the first one's commit and was told what failed.
        await GitAsync(task.CandidateRepository!, default, "merge-base", "--is-ancestor",
            task.Attempts[0].CommitSha!, task.CommitSha!);
        Assert.Equal(task.CommitSha, await GitAsync(task.CandidateRepository!, default, "rev-parse", task.Branch));
        var told = await AssignmentAsync(task.Attempts[1]);
        Assert.Contains("app.txt:1:broken", told);
        Assert.Contains(task.Attempts[0].CommitSha!, told);
        Assert.DoesNotContain("Earlier attempts", await AssignmentAsync(task.Attempts[0]));
        // Text that is not Latin arrives as it was sent.
        Assert.Equal("исправлено", await GitAsync(task.CandidateRepository!, default, "show", $"{task.CommitSha}:done.txt"));
        Assert.All(task.Attempts, a => Assert.True(File.Exists(a.EvidencePath)));
        // The source never receives unmerged work.
        Assert.Equal(fixture.BaseSha, await GitAsync(Source, default, "rev-parse", "HEAD"));
        Assert.Equal("refs/heads/main", await GitAsync(Source, default, "for-each-ref", "--format=%(refname)"));
    }

    [PostgresFact]
    public async Task Unfinished_work_stays_in_the_clone_for_the_next_attempt()
    {
        var project = await ProjectAsync(setup: "echo built> generated.txt");
        var taskId = await TaskAsync(project, """
            first: write a.txt x
            retry: git add a.txt
            retry: git commit -q -m a
            """);

        var task = await WaitAsync(taskId, t => t.Stage == TaskStage.Done);

        Assert.Equal(["Unfinished", "Finished"], task.Attempts.Select(a => a.RunState));
        // What setup made is not blamed on either attempt.
        Assert.Equal(["No new commit.", "Untracked: a.txt"], task.Attempts[0].Problems);
        Assert.Contains("- Untracked: a.txt", await AssignmentAsync(task.Attempts[1]));
        Assert.Equal("x", await GitAsync(task.CandidateRepository!, default, "show", $"{task.CommitSha}:a.txt"));
    }

    [PostgresFact]
    public async Task A_project_whose_checks_already_fail_gets_a_question_and_no_agent()
    {
        var project = await ProjectAsync(check: "exit 1");
        var taskId = await TaskAsync(project, "write a.txt x");

        var task = await WaitAsync(taskId, t => t.State == TaskState.WaitingForHuman);

        Assert.Equal((TaskStage.ToDo, TaskQuestionKind.Baseline), (task.Stage, task.Question!.Kind));
        Assert.Contains("exit 1", task.Question.Prompt);
        Assert.Empty(task.Attempts);
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM execution.agent_runs"));

        var stale = await AnswerAsync(taskId, Guid.NewGuid(), TaskAnswer.Stop);
        Assert.Equal(HttpStatusCode.NotFound, stale.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await AnswerAsync(taskId, task.Question.QuestionId, TaskAnswer.Stop)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await AnswerAsync(taskId, task.Question.QuestionId, TaskAnswer.Retry)).StatusCode);
        Assert.Equal(TaskState.Cancelled, (await GetAsync(taskId)).State);
    }

    [PostgresFact]
    public async Task The_attempt_limit_asks_and_a_retry_grants_exactly_one_more()
    {
        var project = await ProjectAsync(attemptLimit: 1);
        var taskId = await TaskAsync(project, "write a.txt x");

        var first = await WaitAsync(taskId, t => t.State == TaskState.WaitingForHuman);
        Assert.Equal(TaskQuestionKind.AttemptLimit, first.Question!.Kind);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.agent_runs"));

        await AnswerAsync(taskId, first.Question.QuestionId, TaskAnswer.Retry);
        var second = await WaitAsync(taskId,
            t => t.State == TaskState.WaitingForHuman && t.Question!.QuestionId != first.Question.QuestionId);

        Assert.Equal(TaskQuestionKind.AttemptLimit, second.Question!.Kind);
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM execution.agent_runs"));
        Assert.Equal(["Unfinished", "Unfinished", null], second.Attempts.Select(a => a.RunState));
    }

    [PostgresFact]
    public async Task Tasks_wait_their_turn_and_cancel_stops_the_agent()
    {
        var project = await ProjectAsync();
        var running = await TaskAsync(project, "wait 60000");
        var waiting = await TaskAsync(project, "write a.txt x\ncommit a");
        await WaitAsync(running, t => t.Attempts is [{ RunState: "Running" }]);

        Assert.Equal(TaskStage.ToDo, (await GetAsync(waiting)).Stage);
        Assert.Equal(HttpStatusCode.OK, (await http.PostAsJsonAsync($"tasks/{running}/cancel", new { })).StatusCode);

        var cancelled = await WaitAsync(running, t => t.Attempts is [{ RunState: "Stopped" }]);
        Assert.Equal(TaskState.Cancelled, cancelled.State);
        await WaitAsync(waiting, t => t.Stage == TaskStage.Done);
        Assert.Equal(HttpStatusCode.Conflict,
            (await http.PostAsJsonAsync($"tasks/{running}/cancel", new { })).StatusCode);
    }

    [PostgresFact]
    public async Task A_run_stopped_outside_its_task_asks_before_another_attempt()
    {
        var project = await ProjectAsync();
        var taskId = await TaskAsync(project, "first: wait 60000\nwrite a.txt x\ncommit a");
        var running = await WaitAsync(taskId, t => t.Attempts is [{ RunState: "Running" }]);

        // What the `stop <runId>` command does.
        await using (var scope = controller!.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IAgentRuns>().RequestStopAsync(running.Attempts[0].RunId);
        var asked = await WaitAsync(taskId, t => t.State == TaskState.WaitingForHuman);
        Assert.Equal((TaskStage.InProgress, TaskQuestionKind.Run), (asked.Stage, asked.Question!.Kind));
        await AnswerAsync(taskId, asked.Question.QuestionId, TaskAnswer.Retry);

        var task = await WaitAsync(taskId, t => t.Stage == TaskStage.Done);
        Assert.Equal(["Stopped", "Finished"], task.Attempts.Select(a => a.RunState));
    }

    [PostgresFact]
    public async Task A_check_acknowledged_by_the_old_controller_finishes_without_another_agent_run()
    {
        // Recreate the two durable writes of the old controller before the worker can poll.
        // It knew the rehearsal handler, but not workflow.task-checked.
        await ExecuteAsync("""
            CREATE FUNCTION acknowledge_old_check() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                NEW.dispatched_at := now();
                INSERT INTO infrastructure.inbox (message_id, handler_id, task_id, attempt_id, processed_at)
                VALUES (NEW.message_id, 'workflow.candidate-checked', NEW.task_id, NEW.attempt_id, now());
                RETURN NEW;
            END $$;
            CREATE TRIGGER old_controller BEFORE INSERT ON infrastructure.outbox
                FOR EACH ROW WHEN (NEW.event_type = 'CandidateChecked')
                EXECUTE FUNCTION acknowledge_old_check();
            """);

        var project = await ProjectAsync();
        var taskId = await TaskAsync(project, "write a.txt x\ncommit a");
        var task = await WaitAsync(taskId, t => t.Stage == TaskStage.Done);

        var attempt = Assert.Single(task.Attempts);
        Assert.Equal("Passed", attempt.Verdict);
        Assert.Equal(attempt.CommitSha, task.CommitSha);
        Assert.True(File.Exists(attempt.EvidencePath));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.agent_runs"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM verification.reports"));
        Assert.Equal(1, await CountAsync("""
            SELECT count(*) FROM infrastructure.event_log WHERE event_type = 'CandidateChecked'
            """));
        Assert.Equal(2, await CountAsync("""
            SELECT count(*) FROM infrastructure.inbox i JOIN infrastructure.outbox o USING (message_id)
            WHERE o.event_type = 'CandidateChecked' AND o.dispatched_at IS NOT NULL
              AND i.handler_id IN ('workflow.candidate-checked', 'workflow.task-checked')
            """));
    }

    [PostgresFact]
    public async Task A_task_carries_on_after_the_controller_restarts()
    {
        var project = await ProjectAsync();
        var taskId = await TaskAsync(project, "wait 4000\nwrite a.txt x\ncommit a");
        await WaitAsync(taskId, t => t.Attempts is [{ RunState: "Running" }]);

        await StopControllerAsync();
        await StartControllerAsync();
        var task = await WaitAsync(taskId, t => t.Stage == TaskStage.Done);

        Assert.Single(task.Attempts);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.agent_runs"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM verification.reports"));
    }

    [PostgresFact]
    public async Task Requests_that_cannot_be_right_are_refused()
    {
        var project = await ProjectAsync();

        Assert.Equal(HttpStatusCode.NotFound, (await http.PostAsJsonAsync("tasks",
            new { projectId = Guid.NewGuid(), text = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync("tasks",
            new { projectId = project, text = " " })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync("projects",
            new { name = "typo", repository = Source, @base = "main", check = new[] { "exit 0" } })).StatusCode);
        // What a web page could send without asking: a form.
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await http.PostAsync("tasks",
            new FormUrlEncodedContent([new("projectId", project.ToString())]))).StatusCode);
        // A name that points here from somewhere else.
        using var foreign = new HttpRequestMessage(HttpMethod.Get, "tasks");
        foreign.Headers.Host = "factory.example";
        Assert.Equal(HttpStatusCode.BadRequest, (await http.SendAsync(foreign)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"tasks/{Guid.NewGuid()}")).StatusCode);
        Assert.Empty(await ListAsync());
    }

    private async Task StartControllerAsync()
    {
        var standIn = Path.Combine(AppContext.BaseDirectory,
            OperatingSystem.IsWindows() ? "Factory.ClaudeStandIn.exe" : "Factory.ClaudeStandIn");
        controller = FactoryHost.Build([
            "--urls=http://127.0.0.1:0", $"--ConnectionStrings:Factory={ConnectionString}",
            $"--Factory:DataDirectory={Data}", $"--Factory:ClaudeCodeExecutable={standIn}",
            "--Logging:LogLevel:Default=Warning"
        ]);
        await controller.StartAsync();
        var address = controller.Services.GetRequiredService<IServer>().Features
            .Get<IServerAddressesFeature>()!.Addresses.Single();
        http = new HttpClient { BaseAddress = new Uri(address) };
    }

    // As a killed controller would, this leaves running agents alone.
    private async Task StopControllerAsync()
    {
        http.Dispose();
        await controller!.StopAsync();
        await controller.DisposeAsync();
        controller = null;
    }

    private async Task<Guid> ProjectAsync(string check = Check, string? setup = null, int attemptLimit = 3)
    {
        var response = await http.PostAsJsonAsync("projects", new
        {
            name = "sample", repository = Source, @base = "main", checks = new[] { check }, setup, attemptLimit
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("projectId").GetGuid();
    }

    private async Task<Guid> TaskAsync(Guid projectId, string text)
    {
        var response = await http.PostAsJsonAsync("tasks", new { projectId, text });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("taskId").GetGuid();
    }

    private Task<HttpResponseMessage> AnswerAsync(Guid taskId, Guid questionId, TaskAnswer answer)
        => http.PostAsJsonAsync($"tasks/{taskId}/answers", new { questionId, answer }, Json);

    private async Task<TaskDetails> GetAsync(Guid taskId)
        => (await http.GetFromJsonAsync<TaskDetails>($"tasks/{taskId}", Json))!;

    private async Task<List<TaskSummary>> ListAsync()
        => (await http.GetFromJsonAsync<List<TaskSummary>>("tasks", Json))!;

    private async Task<TaskDetails> WaitAsync(Guid taskId, Func<TaskDetails, bool> reached)
    {
        TaskDetails task = null!;
        for (var wait = 0; wait < 600; wait++)
        {
            task = await GetAsync(taskId);
            if (reached(task))
                return task;
            await Task.Delay(200);
        }
        throw new TimeoutException("The task did not get there: " + JsonSerializer.Serialize(task, Json));
    }

    // The stand-in writes what it was given to its error output.
    private static async Task<string> AssignmentAsync(TaskAttemptDetails attempt)
    {
        var line = (await File.ReadAllLinesAsync(Path.Combine(attempt.RunDirectory!, "stderr")))
            .Single(l => l.StartsWith("assignment ", StringComparison.Ordinal));
        return JsonSerializer.Deserialize<string>(line["assignment ".Length..])!;
    }
}
