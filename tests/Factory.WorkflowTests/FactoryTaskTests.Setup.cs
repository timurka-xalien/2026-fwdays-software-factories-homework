using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Factory.Module.Workflow.Contracts;
using Factory.Tests;
using Xunit;
using static Factory.Infrastructure.Local.LocalRepository;

namespace Factory.WorkflowTests;

// A setup task: an agent drafts a project's commands, the factory tries them and the owner approves.
public partial class FactoryTaskTests
{
    [PostgresFact]
    public async Task Approved_commands_are_saved_and_later_tasks_need_no_setup_agent()
    {
        var project = await UnsetProjectAsync();
        var refused = await http.PostAsJsonAsync("tasks", new { projectId = project, text = "write a.txt x" });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

        var taskId = await SetupAsync(project, """
            write factory-setup.json {"setup":"echo ready","checks":["git --version"],"notes":"no tests yet"}
            commit draft
            """);
        var asked = await WaitAsync(taskId, t => t.State == TaskState.WaitingForHuman);

        Assert.Equal((TaskStage.HumanReview, TaskQuestionKind.Approval), (asked.Stage, asked.Question!.Kind));
        var prompt = asked.Question.Prompt;
        Assert.Contains("Setup: echo ready", prompt);
        // What the passing check printed, which is the only sign that it checked something.
        Assert.Contains("git version", prompt);
        Assert.Contains("no tests yet", prompt);
        Assert.True(File.Exists(Assert.Single(asked.Attempts).EvidencePath));
        // Nothing changes before the owner says so.
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM projects.configuration_versions"));

        // The question outlives the controller.
        await StopControllerAsync();
        await StartControllerAsync();
        Assert.Equal(HttpStatusCode.Conflict,
            (await AnswerAsync(taskId, asked.Question.QuestionId, TaskAnswer.Retry)).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await AnswerAsync(taskId, asked.Question.QuestionId, TaskAnswer.Approve)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await AnswerAsync(taskId, asked.Question.QuestionId, TaskAnswer.Approve)).StatusCode);
        Assert.Equal(TaskStage.Done, (await GetAsync(taskId)).Stage);
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM projects.configuration_versions"));
        Assert.Equal(1, await CountAsync("""
            SELECT count(*) FROM projects.configuration_versions
            WHERE revision = 2 AND source->>'setup' = 'echo ready' AND source->'checks' = '["git --version"]'::jsonb
            """));

        var next = await TaskAsync(project, "write a.txt x\ncommit a");
        await WaitAsync(next, t => t.Stage == TaskStage.Done);
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM execution.agent_runs"));
        // The draft never reaches the project.
        Assert.Equal(fixture.BaseSha, await GitAsync(Source, default, "rev-parse", "HEAD"));
    }

    [PostgresFact]
    public async Task A_command_that_only_passes_on_a_changed_project_is_the_owners_to_review()
    {
        var project = await UnsetProjectAsync();
        var taskId = await SetupAsync(project, """
            retry: git rm -q factory-setup.json
            first: write made.txt x
            first: write factory-setup.json {"checks":["git cat-file -e HEAD:made.txt"]}
            retry: write factory-setup.json {"checks":["git cat-file -e HEAD:note.txt"]}
            commit draft
            """);

        // The agent called it passing. The owner still sees the failure, before the agent can react to it.
        var blocked = await WaitAsync(taskId, t => t.State == TaskState.WaitingForHuman);
        Assert.Equal(TaskQuestionKind.Failing, blocked.Question!.Kind);
        Assert.Equal("Failed", Assert.Single(blocked.Attempts).Verdict);

        Assert.Equal(HttpStatusCode.OK, (await http.PostAsJsonAsync($"tasks/{taskId}/answers",
            new { questionId = blocked.Question.QuestionId, answer = "Reject", comment = "Use a file that exists." }))
            .StatusCode);
        var asked = await WaitAsync(taskId,
            t => t.State == TaskState.WaitingForHuman && t.Question!.QuestionId != blocked.Question.QuestionId);

        Assert.Equal(TaskQuestionKind.Approval, asked.Question!.Kind);
        var told = await AssignmentAsync(asked.Attempts[1]);
        Assert.Contains("Use a file that exists.", told);
        Assert.Contains("git cat-file -e HEAD:made.txt — FAILED", told);
    }

    [PostgresFact]
    public async Task A_rejected_or_unreadable_draft_is_drafted_again_with_the_reason()
    {
        var project = await UnsetProjectAsync(attemptLimit: 2);
        // Attempt 1 misspells a key. Attempts 2 and 3 are usable, and the third follows a rejection.
        var taskId = await SetupAsync(project, """
            retry: git rm -q -f --ignore-unmatch factory-setup.json
            first: write factory-setup.json {"check":["exit 0"]}
            retry: write factory-setup.json {"checks":["exit 0"]}
            first: commit draft
            retry: git add -A
            retry: git commit -q --allow-empty -m again
            """);
        var first = await WaitAsync(taskId, t => t.State == TaskState.WaitingForHuman);
        Assert.Equal(["Failed", "Passed"], first.Attempts.Select(a => a.Verdict));
        Assert.Contains("not in the requested format", await AssignmentAsync(first.Attempts[1]));

        Assert.Equal(HttpStatusCode.BadRequest,
            (await AnswerAsync(taskId, first.Question!.QuestionId, TaskAnswer.Reject)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.PostAsJsonAsync($"tasks/{taskId}/answers",
            new { questionId = first.Question.QuestionId, answer = "Reject", comment = "Add the lint too." })).StatusCode);

        // The limit of two is used up, but a rejection pays for its own attempt.
        var second = await WaitAsync(taskId,
            t => t.State == TaskState.WaitingForHuman && t.Question!.QuestionId != first.Question.QuestionId);
        Assert.Equal(TaskQuestionKind.Approval, second.Question!.Kind);
        Assert.Contains("The owner says: Add the lint too.", await AssignmentAsync(second.Attempts[2]));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM projects.configuration_versions"));
    }

    [PostgresFact]
    public async Task A_failing_check_blocks_until_the_owner_fixes_the_project()
    {
        var project = await UnsetProjectAsync();
        var taskId = await SetupAsync(project, """
            write factory-setup.json {"checks":["git --version"],"failing":[{"command":"git cat-file -e HEAD:fixed.txt","reason":"fixed.txt is missing"}],"notes":"one check fails"}
            commit draft
            """);
        var blocked = await WaitAsync(taskId, t => t.State == TaskState.WaitingForHuman);

        Assert.Equal((TaskStage.HumanReview, TaskQuestionKind.Failing), (blocked.Stage, blocked.Question!.Kind));
        Assert.Contains("git cat-file -e HEAD:fixed.txt — FAILED", blocked.Question.Prompt);
        Assert.Contains("Agent's reason: fixed.txt is missing", blocked.Question.Prompt);
        Assert.Contains("Agent's notes: one check fails", blocked.Question.Prompt);
        // A routine approval cannot get past it, and no coding task starts.
        Assert.Equal(HttpStatusCode.Conflict,
            (await AnswerAsync(taskId, blocked.Question.QuestionId, TaskAnswer.Approve)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await http.PostAsJsonAsync("tasks", new { projectId = project, text = "x" })).StatusCode);

        SyntheticRepository.Write(Source, "fixed.txt", "fixed");
        await SyntheticRepository.CommitAsync(Source, "fixed.txt");
        await AnswerAsync(taskId, blocked.Question.QuestionId, TaskAnswer.Retry);
        var asked = await WaitAsync(taskId,
            t => t.State == TaskState.WaitingForHuman && t.Question!.QuestionId != blocked.Question.QuestionId);

        Assert.Equal(TaskQuestionKind.Approval, asked.Question!.Kind);
        // The agent never saw the fix, and the owner is told so.
        Assert.Contains($"Agent's notes about the older commit {fixture.BaseSha}: one check fails", asked.Question.Prompt);
        await AnswerAsync(taskId, asked.Question.QuestionId, TaskAnswer.Approve);
        Assert.Equal(1, await CountAsync("""
            SELECT count(*) FROM projects.configuration_versions
            WHERE revision = 2 AND source->'checks' = '["git --version", "git cat-file -e HEAD:fixed.txt"]'::jsonb
            """));
        // The fix was found without paying for another agent.
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.agent_runs"));
    }

    [PostgresFact]
    public async Task A_failing_check_is_dropped_only_when_the_owner_says_so()
    {
        var project = await UnsetProjectAsync();
        var taskId = await SetupAsync(project, """
            write factory-setup.json {"checks":["git --version"],"failing":[{"command":"exit 3","reason":"fails today"}]}
            commit draft
            """);
        var first = await WaitAsync(taskId, t => t.State == TaskState.WaitingForHuman);

        // Nothing was fixed, so it blocks again.
        await AnswerAsync(taskId, first.Question!.QuestionId, TaskAnswer.Retry);
        var second = await WaitAsync(taskId,
            t => t.State == TaskState.WaitingForHuman && t.Question!.QuestionId != first.Question.QuestionId);
        Assert.Equal(TaskQuestionKind.Failing, second.Question!.Kind);
        Assert.Contains("exited with code 3", second.Question.Prompt);

        Assert.Equal(HttpStatusCode.OK,
            (await AnswerAsync(taskId, second.Question.QuestionId, TaskAnswer.DropFailing)).StatusCode);
        Assert.Equal(TaskStage.Done, (await GetAsync(taskId)).Stage);
        Assert.Equal(1, await CountAsync("""
            SELECT count(*) FROM projects.configuration_versions
            WHERE revision = 2 AND source->'checks' = '["git --version"]'::jsonb
            """));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.agent_runs"));
    }

    [PostgresFact]
    public async Task With_no_passing_check_there_is_nothing_to_drop_to()
    {
        var project = await UnsetProjectAsync();
        var taskId = await SetupAsync(project, """
            write factory-setup.json {"checks":[],"failing":[{"command":"exit 5","reason":"no tests"}]}
            commit draft
            """);

        var asked = await WaitAsync(taskId, t => t.State == TaskState.WaitingForHuman);

        Assert.Equal(TaskQuestionKind.Failing, asked.Question!.Kind);
        Assert.DoesNotContain("DropFailing", asked.Question.Prompt);
        Assert.Equal(HttpStatusCode.Conflict,
            (await AnswerAsync(taskId, asked.Question.QuestionId, TaskAnswer.DropFailing)).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await AnswerAsync(taskId, asked.Question.QuestionId, TaskAnswer.Stop)).StatusCode);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM projects.configuration_versions"));
    }

    [PostgresFact]
    public async Task With_no_command_at_all_the_owner_is_asked_and_nothing_is_saved()
    {
        var project = await UnsetProjectAsync();
        var taskId = await SetupAsync(project, """
            write factory-setup.json {"checks":[],"notes":"add a test first"}
            commit draft
            """);

        var asked = await WaitAsync(taskId, t => t.State == TaskState.WaitingForHuman);

        Assert.Equal((TaskStage.Checks, TaskQuestionKind.Setup), (asked.Stage, asked.Question!.Kind));
        Assert.Contains("add a test first", asked.Question.Prompt);
        Assert.Equal("Inconclusive", Assert.Single(asked.Attempts).Verdict);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM projects.configuration_versions"));
    }

    // Registered with a repository only.
    private async Task<Guid> UnsetProjectAsync(int attemptLimit = 3)
    {
        var response = await http.PostAsJsonAsync("projects",
            new { name = "new", repository = Source, @base = "main", attemptLimit });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("projectId").GetGuid();
    }

    private async Task<Guid> SetupAsync(Guid projectId, string notes)
    {
        var response = await http.PostAsJsonAsync("tasks", new { projectId, kind = "Setup", text = notes });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("taskId").GetGuid();
    }
}
