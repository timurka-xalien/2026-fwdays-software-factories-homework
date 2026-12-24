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
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Factory.WorkflowTests;

public partial class MockExecutionTests : PostgresScenario
{
    private ServiceProvider OpenServices(IAgentRunner? runner = null, IMockBillingProbe? probe = null)
    {
        var services = new ServiceCollection().AddInfrastructure(ConnectionString)
            .AddProjects(ConnectionString).AddExecution(ConnectionString).AddVerification(ConnectionString).AddWorkflow(ConnectionString);
        if (probe != null)
            services.AddSingleton(probe);
        if (runner != null)
            services.AddSingleton(runner);
        return services.BuildServiceProvider(validateScopes: true);
    }

    private sealed class Scenario(IServiceProvider services)
    {
        public ITaskWorkflow Workflow => services.GetRequiredService<ITaskWorkflow>();
        public IProjectRegistry Projects => services.GetRequiredService<IProjectRegistry>();
        public IAttemptRegistry Attempts => services.GetRequiredService<IAttemptRegistry>();

        public async Task<TaskCheckpoint> StartAsync(ProjectSettings settings)
        {
            var project = await Projects.RegisterAsync("Mock", settings);
            var task = await Workflow.StartPausedAsync(project.ProjectId);
            Assert.Equal(AnswerResult.Applied,
                await Workflow.AnswerAsync(task.TaskId, task.QuestionId, HumanAnswer.Continue));
            return task;
        }

        public Task DispatchAsync() => services.GetRequiredService<IContinuationDispatcher>().DispatchPendingAsync(default);
        public Task RunAsync() => services.GetRequiredService<IMockAttemptProcessor>().RunPendingAsync(default);
        public Task DeliverAsync() => services.GetRequiredService<IOutboxDispatcher>().DispatchPendingAsync(default);

        public async Task<TaskCheckpoint> CycleAsync(Guid taskId)
        {
            await DispatchAsync();
            await RunAsync();
            await DeliverAsync();
            return Assert.IsType<TaskCheckpoint>(await Workflow.GetAsync(taskId));
        }
    }

    [PostgresFact]
    public async Task Registered_work_survives_restart_and_competing_processors_publish_one_outcome()
    {
        TaskCheckpoint task;
        await using (var provider = OpenServices())
        await using (var scope = provider.CreateAsyncScope())
        {
            var run = new Scenario(scope.ServiceProvider);
            task = await run.StartAsync(new ProjectSettings(5));
            await run.DispatchAsync();
            Assert.Equal(WorkflowStatus.AwaitingOutcome, (await run.Workflow.GetAsync(task.TaskId))!.Status);
            Assert.Equal(0, await CountAsync("SELECT count(*) FROM infrastructure.outbox"));
        }

        await using var restarted = OpenServices();
        await using var first = restarted.CreateAsyncScope();
        await using var second = restarted.CreateAsyncScope();
        var recovered = new Scenario(first.ServiceProvider);
        await Task.WhenAll(recovered.RunAsync(), new Scenario(second.ServiceProvider).RunAsync());
        await recovered.DeliverAsync();
        Assert.Equal(QuestionKind.Quota, (await recovered.Workflow.GetAsync(task.TaskId))!.Kind);
        Assert.Equal(1, await CountAsync("""
            SELECT count(*) FROM execution.attempts a
            JOIN infrastructure.event_log e ON e.attempt_id = a.id AND e.causation_id = a.request_id
            JOIN infrastructure.outbox o ON o.message_id = e.message_id AND o.payload = e.payload
            WHERE a.outcome = 'QuotaExhausted' AND o.dispatched_at IS NOT NULL
            """));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM infrastructure.event_log"));
    }

    [PostgresFact]
    public async Task Lost_registration_reply_reconciles_before_policy_and_early_delivery_retries()
    {
        await using var provider = OpenServices();
        await using var scope = provider.CreateAsyncScope();
        var run = new Scenario(scope.ServiceProvider);
        var task = await run.StartAsync(new ProjectSettings(5));
        await ExecuteAsync("ALTER TABLE workflow.continuations ADD CONSTRAINT lose_reply CHECK (attempt_id IS NULL)");
        await run.DispatchAsync();
        var saved = Assert.IsType<RegisteredAttempt>(await run.Attempts.FindAsync(task.QuestionId, default));
        Assert.Equal(saved, await run.Attempts.RegisterAsync(saved.Request, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            run.Attempts.RegisterAsync(saved.Request with { Number = 2 }, default));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.attempts WHERE outcome IS NULL"));
        await run.RunAsync();
        await run.DeliverAsync();
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM infrastructure.inbox"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM infrastructure.outbox WHERE dispatched_at IS NULL"));
        Assert.Equal(WorkflowStatus.Ready, (await run.Workflow.GetAsync(task.TaskId))!.Status);
        await ExecuteAsync("ALTER TABLE workflow.continuations DROP CONSTRAINT lose_reply");
        var edited = await run.Projects.UpdateSettingsAsync(task.ProjectId, task.StartVersionId,
            new ProjectSettings(5, BillingMode.Api, QuotaPolicy.Stop));

        await using var restarted = OpenServices();
        await using var fresh = restarted.CreateAsyncScope();
        var recovered = await new Scenario(fresh.ServiceProvider).CycleAsync(task.TaskId);
        Assert.Equal(WorkflowStatus.Stopped, recovered.Status);
        Assert.Equal(saved.AttemptId, recovered.LastAttemptId);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.attempts"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM infrastructure.inbox"));
        Assert.Equal(1, await CountAsync($"""
            SELECT count(*) FROM workflow.continuations c JOIN infrastructure.event_log e
            ON c.attempt_id = e.attempt_id AND c.request_id = e.causation_id
            WHERE e.configuration_version_id = '{task.StartVersionId}' AND c.dispatch_version_id = '{task.StartVersionId}'
            AND c.reaction_version_id = '{edited.VersionId}' AND c.reaction = 'Stop'
            """));
    }

    [PostgresFact]
    public async Task Revocation_prevents_both_a_stale_switch_answer_and_a_queued_switch()
    {
        await using var provider = OpenServices();
        await using var scope = provider.CreateAsyncScope();
        var run = new Scenario(scope.ServiceProvider);
        var allowed = new ProjectSettings(5, AllowSecondaryMockSubscription: true);
        var task = await run.StartAsync(allowed);
        var quota = await run.CycleAsync(task.TaskId);
        Assert.True(quota.CanSwitchProvider);
        var v2 = await run.Projects.UpdateSettingsAsync(task.ProjectId, task.StartVersionId, new ProjectSettings(5));
        Assert.False((await run.Workflow.GetAsync(task.TaskId))!.CanSwitchProvider);
        Assert.Equal(AnswerResult.AnswerNotAllowed,
            await run.Workflow.AnswerAsync(task.TaskId, quota.QuestionId, HumanAnswer.SwitchProvider));
        var v3 = await run.Projects.UpdateSettingsAsync(task.ProjectId, v2.VersionId, allowed);
        Assert.Equal(AnswerResult.Applied,
            await run.Workflow.AnswerAsync(task.TaskId, quota.QuestionId, HumanAnswer.SwitchProvider));
        var v4 = await run.Projects.UpdateSettingsAsync(task.ProjectId, v3.VersionId, v2.Settings);
        var blocked = await run.CycleAsync(task.TaskId);
        Assert.Equal(WorkflowStatus.Blocked, blocked.Status);
        Assert.Equal(v3.VersionId, blocked.Decision!.ConfigurationVersionId);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.attempts"));
        Assert.Equal(1, await CountAsync($"""
            SELECT count(*) FROM workflow.continuations WHERE denied_because = 'SubscriptionRevoked'
            AND dispatch_version_id = '{v4.VersionId}' AND attempt_id IS NULL
            """));
    }

    [PostgresFact]
    public async Task Waiting_requires_a_matching_reset_and_reuses_the_original_subscription()
    {
        await using var provider = OpenServices();
        await using var scope = provider.CreateAsyncScope();
        var run = new Scenario(scope.ServiceProvider);
        foreach (var policy in new[] { QuotaPolicy.WaitForReset, QuotaPolicy.AskHuman })
        {
            var task = await run.StartAsync(new ProjectSettings(5, OnQuotaExhaustion: policy));
            var quota = await run.CycleAsync(task.TaskId);
            if (policy == QuotaPolicy.AskHuman)
                Assert.Equal(AnswerResult.Applied,
                    await run.Workflow.AnswerAsync(task.TaskId, quota.QuestionId, HumanAnswer.WaitForReset));
            Assert.False(await run.Workflow.ConfirmMockResetAsync(task.TaskId, Guid.NewGuid()));
            Assert.Equal(WorkflowStatus.WaitingForReset, (await run.CycleAsync(task.TaskId)).Status);
            Assert.True(await run.Workflow.ConfirmMockResetAsync(task.TaskId, quota.LastAttemptId!.Value));
            Assert.False(await run.Workflow.ConfirmMockResetAsync(task.TaskId, quota.LastAttemptId.Value));
            Assert.Equal(WorkflowStatus.MockCompleted, (await run.CycleAsync(task.TaskId)).Status);
        }
        Assert.Equal(4, await CountAsync("SELECT count(*) FROM execution.attempts WHERE subscription = 'Primary'"));
    }

    [PostgresFact]
    public async Task Switch_policy_needs_permission_and_stop_cannot_be_reopened()
    {
        await using var provider = OpenServices();
        await using var scope = provider.CreateAsyncScope();
        var run = new Scenario(scope.ServiceProvider);
        var settings = new ProjectSettings(5, OnQuotaExhaustion: QuotaPolicy.SwitchProvider);
        var task = await run.StartAsync(settings);
        var quota = await run.CycleAsync(task.TaskId);
        Assert.Equal(WorkflowStatus.WaitingForHuman, quota.Status);
        Assert.False(quota.CanSwitchProvider);
        Assert.Equal(AnswerResult.Applied, await run.Workflow.AnswerAsync(task.TaskId, quota.QuestionId, HumanAnswer.Stop));
        Assert.Equal(AnswerResult.AlreadyResolved,
            await run.Workflow.AnswerAsync(task.TaskId, task.QuestionId, HumanAnswer.Continue));
        Assert.Equal(WorkflowStatus.Stopped, (await run.CycleAsync(task.TaskId)).Status);

        var permitted = await run.StartAsync(settings with { AllowSecondaryMockSubscription = true });
        Assert.Equal(WorkflowStatus.Ready, (await run.CycleAsync(permitted.TaskId)).Status);
        Assert.Equal(WorkflowStatus.MockCompleted, (await run.CycleAsync(permitted.TaskId)).Status);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.attempts WHERE subscription = 'Secondary'"));
        Assert.Equal(3, await CountAsync("SELECT count(*) FROM execution.attempts"));
    }

    private sealed class FailingRunner : IAgentRunner
    {
        public AttemptOutcome Run(RegisteredAttempt attempt, MockBillingRoute route) => AttemptOutcome.Failed;
    }

    [PostgresFact]
    public async Task Fourth_attempt_denied_under_v2_stays_denied_after_v3_restores_the_limit()
    {
        await using var provider = OpenServices(new FailingRunner());
        await using var scope = provider.CreateAsyncScope();
        var run = new Scenario(scope.ServiceProvider);
        var task = await run.StartAsync(new ProjectSettings(5));
        for (var i = 1; i <= 3; i++)
            Assert.Equal(WorkflowStatus.Ready, (await run.CycleAsync(task.TaskId)).Status);

        var v2 = await run.Projects.UpdateSettingsAsync(task.ProjectId, task.StartVersionId, new ProjectSettings(2));
        Assert.Equal(WorkflowStatus.Blocked, (await run.CycleAsync(task.TaskId)).Status);
        var v3 = await run.Projects.UpdateSettingsAsync(task.ProjectId, v2.VersionId, new ProjectSettings(5));
        Assert.Equal(WorkflowStatus.Blocked, (await run.CycleAsync(task.TaskId)).Status);
        Assert.Equal(v3, await run.Projects.GetCurrentAsync(task.ProjectId));
        Assert.Equal(2, (await run.Projects.GetVersionAsync(task.ProjectId, v2.VersionId))!.Settings.AttemptLimit);
        Assert.Equal(3, await CountAsync("SELECT count(*) FROM execution.attempts"));
        Assert.Equal(3, await CountAsync($"SELECT count(*) FROM execution.attempts WHERE configuration_version_id = '{task.StartVersionId}'"));
        Assert.Equal(1, await CountAsync($"""
            SELECT count(*) FROM workflow.continuations WHERE number = 4 AND denied_because = 'AttemptLimit'
            AND dispatch_version_id = '{v2.VersionId}' AND attempt_id IS NULL
            """));
    }

    [PostgresFact]
    public async Task Api_mode_without_a_key_cannot_run_and_failed_publication_leaves_the_same_attempt_pending()
    {
        await using var provider = OpenServices();
        await using var scope = provider.CreateAsyncScope();
        var run = new Scenario(scope.ServiceProvider);
        var api = await run.StartAsync(new ProjectSettings(5, BillingMode.Api));
        var mismatch = await run.CycleAsync(api.TaskId);
        Assert.Equal(WorkflowStatus.WaitingForHuman, mismatch.Status);
        Assert.Equal(QuestionKind.Configuration, mismatch.Kind);
        Assert.Null(mismatch.LastAttemptId);
        var task = await run.StartAsync(new ProjectSettings(5));
        await ExecuteAsync("ALTER TABLE infrastructure.event_log ADD CONSTRAINT force_failure CHECK (false)");
        await run.DispatchAsync();
        await run.RunAsync();
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.attempts WHERE outcome IS NULL"));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM infrastructure.outbox"));
        await ExecuteAsync("ALTER TABLE infrastructure.event_log DROP CONSTRAINT force_failure");
        Assert.Equal(QuestionKind.Quota, (await run.CycleAsync(task.TaskId)).Kind);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.attempts"));
    }

    [PostgresFact]
    public async Task Repeated_outcome_with_a_new_message_id_cannot_reopen_a_resolved_question()
    {
        await using var provider = OpenServices();
        await using var scope = provider.CreateAsyncScope();
        var run = new Scenario(scope.ServiceProvider);
        var task = await run.StartAsync(new ProjectSettings(5));
        var quota = await run.CycleAsync(task.TaskId);
        Assert.Equal(AnswerResult.Applied,
            await run.Workflow.AnswerAsync(task.TaskId, quota.QuestionId, HumanAnswer.Stop));
        await ExecuteAsync("""
            INSERT INTO infrastructure.outbox
                (message_id, event_type, event_version, project_id, task_id, attempt_id, correlation_id,
                 causation_id, configuration_version_id, occurred_at, source_module, payload)
            SELECT gen_random_uuid(), event_type, event_version, project_id, task_id, attempt_id, correlation_id,
                   causation_id, configuration_version_id, occurred_at, source_module, payload
            FROM infrastructure.event_log
            """);
        await run.DeliverAsync();
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM infrastructure.inbox"));
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM workflow.questions"));
        Assert.Equal(WorkflowStatus.Stopped, (await run.Workflow.GetAsync(task.TaskId))!.Status);
    }

    [PostgresFact]
    public async Task Upgrading_step_six_preserves_pending_cancelled_and_ready_tasks()
    {
        var services = new ServiceCollection().AddWorkflow(ConnectionString).AddProjects(ConnectionString);
        var contextType = Assert.Single(services.Select(s => s.ServiceType), t => t.Name == "WorkflowDbContext");
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var db = (DbContext)scope.ServiceProvider.GetRequiredService(contextType);
        await db.Database.MigrateAsync("HumanDecisions");
        var project = await scope.ServiceProvider.GetRequiredService<IProjectRegistry>()
            .RegisterAsync("Upgrade", new ProjectSettings(5));
        var cases = new[] { WorkflowStatus.WaitingForHuman, WorkflowStatus.Cancelled, WorkflowStatus.Ready }
            .Select(status => (status, id: Guid.NewGuid(), question: Guid.NewGuid())).ToArray();
        foreach (var (status, id, question) in cases)
        {
            await ExecuteAsync($"""
                INSERT INTO workflow.tasks (id, project_id, start_version_id, question_id, question)
                VALUES ('{id}', '{project.ProjectId}', '{project.VersionId}', '{question}', 'Original prompt')
                """);
            if (status == WorkflowStatus.WaitingForHuman)
                continue;
            var answer = status == WorkflowStatus.Ready ? HumanAnswer.Continue : HumanAnswer.Cancel;
            await ExecuteAsync($"""
                INSERT INTO workflow.human_decisions (question_id, answer, configuration_version_id)
                VALUES ('{question}', '{answer}', '{project.VersionId}')
                """);
            if (status == WorkflowStatus.Ready)
                await ExecuteAsync($"INSERT INTO workflow.continuations (question_id) VALUES ('{question}')");
        }

        await db.Database.MigrateAsync();
        var workflow = scope.ServiceProvider.GetRequiredService<ITaskWorkflow>();
        foreach (var (status, id, question) in cases)
        {
            var task = Assert.IsType<TaskCheckpoint>(await workflow.GetAsync(id));
            Assert.Equal(status, task.Status);
            Assert.Equal("Original prompt", task.Question);
            Assert.Equal(question, task.QuestionId);
            if (status != WorkflowStatus.WaitingForHuman)
                Assert.Equal(project.VersionId, task.Decision!.ConfigurationVersionId);
        }
        Assert.Equal(1, await CountAsync($"""
            SELECT count(*) FROM workflow.continuations WHERE request_id = '{cases[2].question}'
            AND task_id = '{cases[2].id}' AND number = 1 AND subscription = 'Primary'
            """));
    }
}
