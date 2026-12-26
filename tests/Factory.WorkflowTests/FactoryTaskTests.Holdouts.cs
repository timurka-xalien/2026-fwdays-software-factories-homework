using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Factory.Module.Verification.Contracts;
using Factory.Module.Workflow.Contracts;
using Factory.Tests;
using Xunit;
using static Factory.Infrastructure.Local.LocalRepository;

namespace Factory.WorkflowTests;

public partial class FactoryTaskTests
{
    private string Replay => Path.Combine(Data, "replay");

    private async Task<TaskDetails> DraftAsync(Guid projectId, string text, HoldoutSuite suite)
    {
        Directory.CreateDirectory(Replay);
        await File.WriteAllTextAsync(Path.Combine(Replay, "draft.json"), JsonSerializer.Serialize(suite, Json));
        var response = await http.PostAsJsonAsync("tasks", new { projectId, kind = "Holdout", text });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("taskId").GetGuid();
        var draft = await WaitAsync(id, t => t.State == TaskState.WaitingForHuman);
        Assert.Equal(TaskQuestionKind.Approval, draft.Question!.Kind);
        Assert.Contains(HoldoutSuite.FileName(Data, draft.HoldoutVersion!), draft.Question.Prompt);
        return draft;
    }

    private async Task<Guid> StartWithHoldoutAsync(TaskDetails draft)
    {
        var response = await http.PostAsJsonAsync("tasks", new { draft.ProjectId, holdoutTaskId = draft.TaskId });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("taskId").GetGuid();
    }

    [PostgresFact]
    public async Task Holdout_catches_hardcoded_examples_and_only_the_requirement_reaches_the_repair()
    {
        // The public check passes before the module exists, then checks the two visible examples.
        SyntheticRepository.Write(Source, "public.cjs", """
            if (require('fs').existsSync('double.cjs')) {
                const double = require('./double.cjs');
                if (double(1) !== 2 || double(2) !== 4) process.exit(1);
            }
            """);
        await SyntheticRepository.CommitAsync(Source, "public.cjs");
        var project = await ProjectAsync("node public.cjs");
        var secret = Guid.NewGuid().ToString("N");
        const string requirement = "Double any integer.";
        var draft = await DraftAsync(project, """
            requirement Double any integer. Examples 1 -> 2 and 2 -> 4.
            first: write double.cjs module.exports = n => ({1:2,2:4})[n];
            retry: write double.cjs module.exports = n => n * 2;
            commit solution
            """, new([
                new(requirement, "node {script}", "cjs", "if (require('./double.cjs')(1) !== 2) process.exit(1);"),
                new(requirement, "node {script}", "cjs", $$"""
                    console.error('{{secret}}');
                    if (require('./double.cjs')(397) !== 794) process.exit(7);
                    """)
            ]));
        Assert.Null(Assert.Single(draft.Attempts).CommitSha);
        Assert.Null(draft.CandidateRepository);
        Assert.DoesNotContain(secret, JsonSerializer.Serialize(draft));
        var request = new { projectId = project, holdoutTaskId = draft.TaskId };
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync("tasks", request)).StatusCode);

        await StopControllerAsync();
        await StartControllerAsync();
        Assert.Equal(HttpStatusCode.OK,
            (await AnswerAsync(draft.TaskId, draft.Question!.QuestionId, TaskAnswer.Approve)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await AnswerAsync(draft.TaskId, draft.Question.QuestionId, TaskAnswer.Approve)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync("tasks",
            new { request.projectId, request.holdoutTaskId, text = "another request" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync("tasks",
            new { projectId = await ProjectAsync(), request.holdoutTaskId })).StatusCode);

        var id = await StartWithHoldoutAsync(draft);
        var task = await WaitAsync(id, t => t.Stage == TaskStage.Done || t.State == TaskState.WaitingForHuman);
        Assert.Equal(TaskStage.Done, task.Stage);
        Assert.Equal(draft.TaskId, task.HoldoutTaskId);
        Assert.Equal(draft.HoldoutVersion, task.HoldoutVersion);
        Assert.Equal(["HoldoutFailed", "HoldoutsPassed"], task.Attempts.Select(a => a.VerdictReason));
        Assert.Equal(task.Attempts[1].CommitSha, task.CommitSha);
        var repair = await AssignmentAsync(task.Attempts[1]);
        Assert.Contains("failed this requirement: " + requirement, repair);
        Assert.Contains(task.Attempts[0].CommitSha!, repair);
        foreach (var attempt in task.Attempts)
        {
            var evidence = await File.ReadAllTextAsync(attempt.EvidencePath!);
            var prompt = await AssignmentAsync(attempt);
            foreach (var hidden in new[] { secret, "(397)", "node {script}", "console.error" })
            {
                Assert.DoesNotContain(hidden, prompt);
                Assert.DoesNotContain(hidden, evidence);
            }
            Assert.Contains(draft.HoldoutVersion!, evidence);
            var result = JsonDocument.Parse(evidence).RootElement.GetProperty("result").Deserialize<CheckResult>()!;
            Assert.True(Assert.Single(result.Steps!).Succeeded);
            Assert.Equal(2, result.Holdouts!.Count);
            Assert.Equal(attempt.Number == 1 ? 7 : 0, result.Holdouts[1].ExitCode);
        }
        Assert.DoesNotContain("holdout-", await GitAsync(task.CandidateRepository!, default, "ls-tree",
            "-r", "--name-only", task.CommitSha!));
        Assert.Empty(Directory.GetDirectories(Path.Combine(Data, "checks")));
        Assert.Equal(0, await CountAsync($"SELECT count(*) FROM infrastructure.event_log WHERE payload::text LIKE '%{secret}%'"));
    }

    [PostgresFact]
    public async Task Public_failure_precedes_holdouts_and_keeps_its_normal_repair_feedback()
    {
        var project = await ProjectAsync();
        var draft = await DraftAsync(project, """
            first: write app.txt broken
            retry: git rm -q app.txt
            retry: write result.txt ok
            commit work
            """, new([new("result.txt", "node {script}", "cjs", "require('fs').statSync('result.txt');")]));
        await AnswerAsync(draft.TaskId, draft.Question!.QuestionId, TaskAnswer.Approve);
        var id = await StartWithHoldoutAsync(draft);
        var task = await WaitAsync(id, t => t.Stage == TaskStage.Done || t.State == TaskState.WaitingForHuman);
        Assert.Equal(["CheckFailed", "HoldoutsPassed"], task.Attempts.Select(a => a.VerdictReason));
        Assert.Contains("app.txt:1:broken", await AssignmentAsync(task.Attempts[1]));
        var first = await File.ReadAllTextAsync(task.Attempts[0].EvidencePath!);
        Assert.DoesNotContain("\"Holdouts\"", first);
    }

    [PostgresFact]
    public async Task Changed_holdout_pauses_the_check_and_retry_does_not_spend_another_run()
    {
        var project = await ProjectAsync("git --version");
        var draft = await DraftAsync(project, "write result.txt ok\ncommit result",
            new([new("result.txt", "node {script}", "js", "require('fs').statSync('result.txt');")]));
        var file = HoldoutSuite.FileName(Data, draft.HoldoutVersion!);
        var original = await File.ReadAllBytesAsync(file);
        await File.AppendAllTextAsync(file, " ");
        Assert.Equal(HttpStatusCode.BadRequest,
            (await AnswerAsync(draft.TaskId, draft.Question!.QuestionId, TaskAnswer.Approve)).StatusCode);
        await File.WriteAllBytesAsync(file, original);
        Assert.Equal(HttpStatusCode.OK,
            (await AnswerAsync(draft.TaskId, draft.Question.QuestionId, TaskAnswer.Approve)).StatusCode);

        var id = await StartWithHoldoutAsync(draft);
        await File.AppendAllTextAsync(file, " ");
        var paused = await WaitAsync(id, t => t.State == TaskState.WaitingForHuman);
        Assert.Equal(TaskQuestionKind.Check, paused.Question!.Kind);
        Assert.Equal("HoldoutUnavailable", Assert.Single(paused.Attempts).VerdictReason);
        await File.WriteAllBytesAsync(file, original);
        await AnswerAsync(id, paused.Question.QuestionId, TaskAnswer.Retry);
        var done = await WaitAsync(id, t => t.Stage == TaskStage.Done);
        Assert.Equal("HoldoutsPassed", Assert.Single(done.Attempts).VerdictReason);
        Assert.Equal(paused.Attempts[0].CommitSha, done.CommitSha);
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM verification.reports"));
    }

    [PostgresFact]
    public async Task Rejecting_a_holdout_returns_feedback_only_to_the_drafter_and_never_runs_the_draft()
    {
        var project = await ProjectAsync();
        var marker = Path.Combine(Data, "executed");
        var draft = await DraftAsync(project, "write file ok\ncommit done",
            new([new("file", "node {script}", "js", $"require('fs').writeFileSync({JsonSerializer.Serialize(marker)}, 'x');")]));
        var response = await http.PostAsJsonAsync($"tasks/{draft.TaskId}/answers",
            new { draft.Question!.QuestionId, answer = "Reject", comment = "Cover more cases." });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var second = await WaitAsync(draft.TaskId, t => t.Question is not null &&
            t.Question.QuestionId != draft.Question.QuestionId);
        Assert.Contains("Cover more cases.", await AssignmentAsync(second.Attempts[1]));
        await AnswerAsync(second.TaskId, second.Question!.QuestionId, TaskAnswer.Stop);
        Assert.False(File.Exists(marker));
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync("tasks",
            new { projectId = project, holdoutTaskId = draft.TaskId })).StatusCode);
    }
}

public class HoldoutFormatTests
{
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"checks\": []}")]
    [InlineData("{\"checks\": [null]}")]
    [InlineData("{\"checks\": [{\"requirement\":\"secret\",\"command\":\"node {script}\",\"extension\":\"js\",\"script\":\"x\"}]}")]
    [InlineData("{\"checks\": [{\"requirement\":\"given\",\"command\":\"exit 0\",\"extension\":\"js\",\"script\":\"x\"}]}")]
    [InlineData("{\"checks\": [{\"requirement\":\"given\",\"command\":\"node {script}\",\"extension\":\"../js\",\"script\":\"x\"}]}")]
    public void Holdout_rejects_unusable_drafts_and_nonpublic_feedback(string reply)
        => Assert.Null(HoldoutSuite.Parse(reply, "given"));
}
