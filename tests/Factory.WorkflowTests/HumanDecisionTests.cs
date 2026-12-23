using Factory.Module.Projects;
using Factory.Module.Projects.Contracts;
using Factory.Module.Workflow;
using Factory.Module.Workflow.Contracts;
using Factory.Tests;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Factory.WorkflowTests;

public class HumanDecisionTests : PostgresScenario
{
    private ServiceProvider OpenServices() => new ServiceCollection()
        .AddProjects(ConnectionString).AddWorkflow(ConnectionString).BuildServiceProvider(validateScopes: true);

    private static async Task<TaskCheckpoint> PauseAsync(IServiceProvider services)
    {
        var projects = services.GetRequiredService<IProjectRegistry>();
        var project = await projects.RegisterAsync("Checkpoint", new ProjectSettings(5));
        return await services.GetRequiredService<ITaskWorkflow>().StartPausedAsync(project.ProjectId);
    }

    [PostgresFact]
    public async Task Concurrent_answers_resolve_once_and_schedule_one_continuation()
    {
        await using var provider = OpenServices();
        await using var scope = provider.CreateAsyncScope();
        var task = await PauseAsync(scope.ServiceProvider);

        async Task<AnswerResult> ContinueAsync()
        {
            await using var writer = provider.CreateAsyncScope();
            return await writer.ServiceProvider.GetRequiredService<ITaskWorkflow>()
                .AnswerAsync(task.TaskId, task.QuestionId, HumanAnswer.Continue);
        }

        // Prove both controller requests reached PostgreSQL before letting either complete.
        await using var gate = new NpgsqlConnection(ConnectionString);
        await gate.OpenAsync();
        await using var transaction = await gate.BeginTransactionAsync();
        await using var command = new NpgsqlCommand("LOCK TABLE workflow.tasks IN EXCLUSIVE MODE", gate);
        await command.ExecuteNonQueryAsync();
        var answers = Task.WhenAll(ContinueAsync(), ContinueAsync());
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            while (await CountAsync("""
                SELECT count(*) FROM pg_locks WHERE relation = 'workflow.tasks'::regclass
                AND database = (SELECT oid FROM pg_database WHERE datname = current_database())
                AND mode = 'RowShareLock' AND NOT granted
                """) < 2)
                await Task.Delay(25, timeout.Token);
        }
        finally
        {
            await transaction.RollbackAsync();
            await answers;
        }

        var results = await answers;
        Assert.Single(results, r => r == AnswerResult.Applied);
        Assert.Single(results, r => r == AnswerResult.AlreadyResolved);
        var workflow = scope.ServiceProvider.GetRequiredService<ITaskWorkflow>();
        Assert.Equal(AnswerResult.AlreadyResolved,
            await workflow.AnswerAsync(task.TaskId, task.QuestionId, HumanAnswer.Cancel));
        Assert.Equal(WorkflowStatus.Ready, (await workflow.GetAsync(task.TaskId))!.Status);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM workflow.human_decisions"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM workflow.continuations"));
    }

    [PostgresFact]
    public async Task Cancellation_uses_the_current_version_and_a_late_continue_cannot_reverse_it()
    {
        await using var provider = OpenServices();
        await using var scope = provider.CreateAsyncScope();
        var projects = scope.ServiceProvider.GetRequiredService<IProjectRegistry>();
        var workflow = scope.ServiceProvider.GetRequiredService<ITaskWorkflow>();
        var task = await PauseAsync(scope.ServiceProvider);
        var changed = await projects.UpdateSettingsAsync(task.ProjectId, task.StartVersionId, new ProjectSettings(2));
        Assert.Equal(AnswerResult.Applied,
            await workflow.AnswerAsync(task.TaskId, task.QuestionId, HumanAnswer.Cancel));
        var restored = await projects.UpdateSettingsAsync(task.ProjectId, changed.VersionId, new ProjectSettings(5));

        await using var fresh = provider.CreateAsyncScope();
        var reopened = fresh.ServiceProvider.GetRequiredService<ITaskWorkflow>();
        Assert.Equal(AnswerResult.AlreadyResolved,
            await reopened.AnswerAsync(task.TaskId, task.QuestionId, HumanAnswer.Continue));
        var cancelled = Assert.IsType<TaskCheckpoint>(await reopened.GetAsync(task.TaskId));
        Assert.Equal(WorkflowStatus.Cancelled, cancelled.Status);
        Assert.Equal(task.StartVersionId, cancelled.StartVersionId);
        Assert.Equal(changed.VersionId, cancelled.Decision!.ConfigurationVersionId);
        Assert.Equal(changed, await projects.GetVersionAsync(task.ProjectId, cancelled.Decision.ConfigurationVersionId));
        Assert.Equal(restored, await projects.GetCurrentAsync(task.ProjectId));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM workflow.continuations"));
    }

    [PostgresFact]
    public async Task Wrong_question_or_inactive_project_cannot_unlock_a_task()
    {
        await using var provider = OpenServices();
        await using var scope = provider.CreateAsyncScope();
        var workflow = scope.ServiceProvider.GetRequiredService<ITaskWorkflow>();
        var projects = scope.ServiceProvider.GetRequiredService<IProjectRegistry>();
        var task = await PauseAsync(scope.ServiceProvider);
        var other = await PauseAsync(scope.ServiceProvider);
        Assert.Equal(AnswerResult.QuestionNotFound,
            await workflow.AnswerAsync(task.TaskId, other.QuestionId, HumanAnswer.Continue));

        await projects.ArchiveAsync(task.ProjectId, task.StartVersionId);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => workflow.StartPausedAsync(task.ProjectId));
        Assert.Equal(AnswerResult.ProjectInactive,
            await workflow.AnswerAsync(task.TaskId, task.QuestionId, HumanAnswer.Continue));
        Assert.Equal(task, await workflow.GetAsync(task.TaskId));
        Assert.Equal(other, await workflow.GetAsync(other.TaskId));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM workflow.continuations"));
    }

    private async Task FailContinueAsync(ITaskWorkflow workflow, TaskCheckpoint task)
    {
        await ExecuteAsync("ALTER TABLE workflow.continuations ADD CONSTRAINT force_failure CHECK (false)");
        var error = await Record.ExceptionAsync(() =>
            workflow.AnswerAsync(task.TaskId, task.QuestionId, HumanAnswer.Continue));
        Assert.Equal("force_failure", Assert.IsType<PostgresException>(error?.GetBaseException()).ConstraintName);
        await ExecuteAsync("ALTER TABLE workflow.continuations DROP CONSTRAINT force_failure");
    }

    [PostgresFact]
    public async Task A_later_save_in_the_same_scope_cannot_replay_a_failed_continue()
    {
        await using var provider = OpenServices();
        await using var scope = provider.CreateAsyncScope();
        var workflow = scope.ServiceProvider.GetRequiredService<ITaskWorkflow>();
        var task = await PauseAsync(scope.ServiceProvider);
        await FailContinueAsync(workflow, task);

        await workflow.StartPausedAsync(task.ProjectId);
        Assert.Equal(task, await workflow.GetAsync(task.TaskId));
        Assert.Equal(AnswerResult.Applied,
            await workflow.AnswerAsync(task.TaskId, task.QuestionId, HumanAnswer.Cancel));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM workflow.continuations"));
    }

    [PostgresFact]
    public async Task Failed_continuation_leaves_the_question_open_for_a_retry_with_fresh_settings()
    {
        await using var provider = OpenServices();
        TaskCheckpoint task;
        await using (var scope = provider.CreateAsyncScope())
        {
            var workflow = scope.ServiceProvider.GetRequiredService<ITaskWorkflow>();
            task = await PauseAsync(scope.ServiceProvider);
            await FailContinueAsync(workflow, task);
        }

        await using var retry = provider.CreateAsyncScope();
        var projects = retry.ServiceProvider.GetRequiredService<IProjectRegistry>();
        var reopened = retry.ServiceProvider.GetRequiredService<ITaskWorkflow>();
        Assert.Equal(task, await reopened.GetAsync(task.TaskId));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM workflow.continuations"));
        var changed = await projects.UpdateSettingsAsync(task.ProjectId, task.StartVersionId, new ProjectSettings(3));
        Assert.Equal(AnswerResult.Applied,
            await reopened.AnswerAsync(task.TaskId, task.QuestionId, HumanAnswer.Continue));
        var ready = Assert.IsType<TaskCheckpoint>(await reopened.GetAsync(task.TaskId));
        Assert.Equal(WorkflowStatus.Ready, ready.Status);
        Assert.Equal(changed.VersionId, ready.Decision!.ConfigurationVersionId);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM workflow.continuations"));
    }
}

public class ValidationTests
{
    [Fact]
    public async Task An_unspecified_answer_never_defaults_to_permission()
    {
        await using var provider = new ServiceCollection().AddProjects(null).AddWorkflow(null).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var workflow = scope.ServiceProvider.GetRequiredService<ITaskWorkflow>();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            workflow.AnswerAsync(Guid.NewGuid(), Guid.NewGuid(), default));
    }
}
