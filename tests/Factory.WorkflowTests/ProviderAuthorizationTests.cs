using Factory.Module.Execution.Contracts;
using Factory.Module.Projects;
using Factory.Module.Projects.Contracts;
using Factory.Module.Workflow;
using Factory.Module.Workflow.Contracts;
using Factory.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Factory.WorkflowTests;

public partial class MockExecutionTests
{
    private static readonly MockBillingEvidence SubscriptionAccount = new(MockSubscription.Primary, MockLogin.Subscription,
        SubscriptionConfigured: true, ApiKeyConfigured: false);

    private static readonly MockBillingEvidence Key = new(MockSubscription.Primary, MockLogin.ApiKey,
        SubscriptionConfigured: false, ApiKeyConfigured: true);

    private sealed class Probe(MockBillingEvidence? evidence) : IMockBillingProbe
    {
        internal MockBillingEvidence? Evidence { get; set; } = evidence;
        internal bool Unavailable { get; set; }
        internal List<MockSubscription> Requests { get; } = [];

        public Task<MockBillingEvidence?> ReadAsync(MockSubscription subscription, CancellationToken token)
        {
            Requests.Add(subscription);
            if (Unavailable)
                throw new IOException("private diagnostic from the provider");
            return Task.FromResult(Evidence);
        }
    }

    [PostgresFact]
    public async Task Upgrade_preserves_the_kind_and_order_of_existing_quota_and_recovery_questions()
    {
        var services = new ServiceCollection().AddWorkflow(ConnectionString).AddProjects(ConnectionString);
        var context = Assert.Single(services.Select(s => s.ServiceType), t => t.Name == "WorkflowDbContext");
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var db = (DbContext)scope.ServiceProvider.GetRequiredService(context);
        await db.Database.MigrateAsync("CandidateReview");
        var task = Guid.NewGuid();
        var last = Guid.NewGuid();
        await ExecuteAsync($"""
            INSERT INTO workflow.tasks (id, project_id, start_version_id, status)
            VALUES ('{task}', gen_random_uuid(), gen_random_uuid(), 'WaitingForHuman');
            INSERT INTO workflow.questions (id, task_id, after_attempt, prompt) VALUES
              (gen_random_uuid(), '{task}', 0, 'Start'),
              (gen_random_uuid(), '{task}', 1, 'Quota'),
              ('{last}', '{task}', 3, 'Recovery');
            INSERT INTO workflow.continuations (request_id, task_id, number, subscription, reaction) VALUES
              (gen_random_uuid(), '{task}', 1, 'Primary', 'AskHuman'),
              (gen_random_uuid(), '{task}', 2, 'Primary', 'Retry'),
              (gen_random_uuid(), '{task}', 3, 'Primary', 'ReviewInterruption');
            """);
        await db.Database.MigrateAsync();
        var saved = await scope.ServiceProvider.GetRequiredService<ITaskWorkflow>().GetAsync(task);
        Assert.Equal(last, saved!.QuestionId);
        Assert.Equal(QuestionKind.Recovery, saved.Kind);
        Assert.Equal(3, await CountAsync("""
            SELECT count(*) FROM workflow.questions WHERE kind = prompt AND
              ((sequence = 0 AND after_attempt = 0) OR (sequence = 1 AND after_attempt = 1)
               OR (sequence = 2 AND after_attempt = 3))
            """));
    }

    [PostgresFact]
    public async Task Both_credentials_are_a_configuration_error_in_either_mode_and_recheck_never_overrides()
    {
        var probe = new Probe(SubscriptionAccount with { ApiKeyConfigured = true });
        TaskCheckpoint paused;
        await using (var provider = OpenServices(probe: probe))
        await using (var scope = provider.CreateAsyncScope())
        {
            var run = new Scenario(scope.ServiceProvider);
            var first = await run.StartAsync(new ProjectSettings(1));
            paused = await run.CycleAsync(first.TaskId);
            Assert.Equal(QuestionKind.Configuration, paused.Kind);
            Assert.Contains("Both a subscription and an API key", paused.Question);
            Assert.Null(paused.LastAttemptId);
            Assert.Equal(AnswerResult.AnswerNotAllowed,
                await run.Workflow.AnswerAsync(first.TaskId, paused.QuestionId, HumanAnswer.Continue));
            Assert.Equal(AnswerResult.AnswerNotAllowed,
                await run.Workflow.AnswerAsync(first.TaskId, paused.QuestionId, HumanAnswer.SwitchProvider));

            probe.Evidence = Key with { SubscriptionConfigured = true };
            var api = await run.StartAsync(new ProjectSettings(1, BillingMode.Api));
            var conflict = await run.CycleAsync(api.TaskId);
            Assert.Equal(QuestionKind.Configuration, conflict.Kind);
            Assert.Equal(AnswerResult.Applied,
                await run.Workflow.AnswerAsync(api.TaskId, conflict.QuestionId, HumanAnswer.Stop));
        }

        await using var restarted = OpenServices(probe: probe);
        await using var fresh = restarted.CreateAsyncScope();
        var resumed = new Scenario(fresh.ServiceProvider);
        Assert.Equal(paused, await resumed.Workflow.GetAsync(paused.TaskId));
        Assert.Equal(AnswerResult.Applied,
            await resumed.Workflow.AnswerAsync(paused.TaskId, paused.QuestionId, HumanAnswer.Recheck));
        var repeated = await resumed.CycleAsync(paused.TaskId);
        Assert.NotEqual(paused.QuestionId, repeated.QuestionId);
        Assert.Equal(QuestionKind.Configuration, repeated.Kind);
        Assert.Equal(AnswerResult.AlreadyResolved,
            await resumed.Workflow.AnswerAsync(paused.TaskId, paused.QuestionId, HumanAnswer.Recheck));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM execution.attempts"));
        Assert.Equal(3, await CountAsync("""
            SELECT count(*) FROM workflow.authorization_checks a JOIN workflow.questions q USING (id)
            WHERE a.result = 'ConflictingCredentials' AND q.kind = 'Configuration' AND a.attempt_id IS NULL
            """));

        probe.Evidence = SubscriptionAccount;
        Assert.Equal(repeated, await resumed.CycleAsync(paused.TaskId));
        Assert.Equal(AnswerResult.Applied,
            await resumed.Workflow.AnswerAsync(paused.TaskId, repeated.QuestionId, HumanAnswer.Recheck));
        await ExecuteAsync("ALTER TABLE workflow.continuations ADD CONSTRAINT lose_reply CHECK (attempt_id IS NULL)");
        await resumed.DispatchAsync();
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.attempts"));
        await ExecuteAsync("ALTER TABLE workflow.continuations DROP CONSTRAINT lose_reply");
        var quota = await resumed.CycleAsync(paused.TaskId);
        Assert.Equal(QuestionKind.Quota, quota.Kind);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.attempts WHERE number = 1"));
        Assert.Equal(1, await CountAsync($"""
            SELECT count(*) FROM workflow.continuations WHERE task_id = '{paused.TaskId}'
              AND denied_because IS NULL AND attempt_id = '{quota.LastAttemptId}'
            """));
    }

    [PostgresFact]
    public async Task A_supplied_key_authorizes_only_explicit_API_mode_and_never_falls_back_from_subscription()
    {
        var probe = new Probe(Key);
        await using var provider = OpenServices(probe: probe);
        await using var scope = provider.CreateAsyncScope();
        var run = new Scenario(scope.ServiceProvider);
        var subscription = await run.StartAsync(new ProjectSettings(1));
        var mismatch = await run.CycleAsync(subscription.TaskId);
        Assert.Equal(QuestionKind.Configuration, mismatch.Kind);
        Assert.Null(mismatch.LastAttemptId);
        var api = await run.StartAsync(new ProjectSettings(1, BillingMode.Api));
        var result = await run.CycleAsync(api.TaskId);
        Assert.Equal(WorkflowStatus.MockCompleted, result.Status);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.attempts"));
        Assert.Equal(2, await CountAsync($"""
            SELECT count(*) FROM workflow.authorization_checks WHERE result = 'ApiKey'
              AND configuration_version_id = '{api.StartVersionId}'
            """));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM infrastructure.event_log"));
    }

    [PostgresFact]
    public async Task Subscription_registration_and_launch_require_no_provider_spending_settings()
    {
        var probe = new Probe(SubscriptionAccount);
        await using var provider = OpenServices(probe: probe);
        await using var scope = provider.CreateAsyncScope();
        var run = new Scenario(scope.ServiceProvider);
        var task = await run.StartAsync(new ProjectSettings(2));
        var result = await run.CycleAsync(task.TaskId);
        Assert.Equal(QuestionKind.Quota, result.Kind);
        Assert.NotNull(result.LastAttemptId);
        Assert.Equal(2, await CountAsync("""
            SELECT count(DISTINCT stage) FROM workflow.authorization_checks WHERE result = 'Subscription'
            """));
    }

    [PostgresFact]
    public async Task Unknown_credentials_pause_before_registration()
    {
        var probe = new Probe(null);
        await using var provider = OpenServices(probe: probe);
        await using var scope = provider.CreateAsyncScope();
        var run = new Scenario(scope.ServiceProvider);
        MockBillingEvidence?[] unsafeCases =
        [
            null, SubscriptionAccount with { Login = MockLogin.Unknown },
            SubscriptionAccount with { SubscriptionConfigured = null }, SubscriptionAccount with { ApiKeyConfigured = null }
        ];
        foreach (var evidence in unsafeCases)
        {
            probe.Evidence = evidence;
            var task = await run.StartAsync(new ProjectSettings(2));
            var paused = await run.CycleAsync(task.TaskId);
            Assert.Equal(WorkflowStatus.WaitingForHuman, paused.Status);
            Assert.Equal(QuestionKind.Authorization, paused.Kind);
            Assert.False(paused.CanSwitchProvider);
            Assert.Null(paused.LastAttemptId);
        }
        probe.Unavailable = true;
        var unavailable = await run.StartAsync(new ProjectSettings(2));
        var failed = await run.CycleAsync(unavailable.TaskId);
        Assert.Equal(QuestionKind.Authorization, failed.Kind);
        Assert.DoesNotContain("private diagnostic", failed.Question);
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM execution.attempts"));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM infrastructure.event_log"));
        Assert.Equal(unsafeCases.Length + 1, await CountAsync("SELECT count(*) FROM workflow.authorization_checks"));
    }

    [PostgresFact]
    public async Task Retry_reset_and_switch_check_fresh_evidence_for_the_selected_account()
    {
        var probe = new Probe(SubscriptionAccount);
        await using (var provider = OpenServices(new FailingRunner(), probe))
        await using (var scope = provider.CreateAsyncScope())
        {
            var run = new Scenario(scope.ServiceProvider);
            var task = await run.StartAsync(new ProjectSettings(2));
            Assert.Equal(WorkflowStatus.Ready, (await run.CycleAsync(task.TaskId)).Status);
            probe.Evidence = SubscriptionAccount with { Login = MockLogin.Unknown };
            Assert.Equal(QuestionKind.Authorization, (await run.CycleAsync(task.TaskId)).Kind);
        }

        await using var fresh = OpenServices(probe: probe);
        await using var writer = fresh.CreateAsyncScope();
        var resumed = new Scenario(writer.ServiceProvider);
        probe.Evidence = SubscriptionAccount;
        var wait = await resumed.StartAsync(new ProjectSettings(2, OnQuotaExhaustion: QuotaPolicy.WaitForReset));
        var waiting = await resumed.CycleAsync(wait.TaskId);
        Assert.True(await resumed.Workflow.ConfirmMockResetAsync(wait.TaskId, waiting.LastAttemptId!.Value));
        probe.Evidence = null;
        Assert.Equal(QuestionKind.Authorization, (await resumed.CycleAsync(wait.TaskId)).Kind);
        probe.Evidence = SubscriptionAccount;
        var change = await resumed.StartAsync(new ProjectSettings(2, AllowSecondaryMockSubscription: true));
        var quota = await resumed.CycleAsync(change.TaskId);
        await resumed.Workflow.AnswerAsync(change.TaskId, quota.QuestionId, HumanAnswer.SwitchProvider);
        var wrong = await resumed.CycleAsync(change.TaskId);
        Assert.Equal(QuestionKind.Configuration, wrong.Kind);
        Assert.Equal(MockSubscription.Secondary, probe.Requests.Last());
        Assert.Equal(3, await CountAsync("SELECT count(*) FROM execution.attempts"));
        probe.Evidence = SubscriptionAccount with { Subscription = MockSubscription.Secondary };
        await resumed.Workflow.AnswerAsync(change.TaskId, wrong.QuestionId, HumanAnswer.Recheck);
        Assert.Equal(WorkflowStatus.MockCompleted, (await resumed.CycleAsync(change.TaskId)).Status);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.attempts WHERE subscription = 'Secondary'"));
    }

    [PostgresFact]
    public async Task Launch_rechecks_project_version_and_stopping_a_registered_attempt_prevents_execution()
    {
        var probe = new Probe(SubscriptionAccount);
        await using var provider = OpenServices(probe: probe);
        await using var scope = provider.CreateAsyncScope();
        var run = new Scenario(scope.ServiceProvider);
        var task = await run.StartAsync(new ProjectSettings(2));
        await run.DispatchAsync();
        var v2 = await run.Projects.UpdateSettingsAsync(task.ProjectId, task.StartVersionId,
            new ProjectSettings(2, BillingMode.Api));
        await run.RunAsync();
        var paused = (await run.Workflow.GetAsync(task.TaskId))!;
        Assert.Equal(QuestionKind.Configuration, paused.Kind);
        Assert.NotNull(paused.LastAttemptId);
        Assert.Equal(1, await CountAsync($"""
            SELECT count(*) FROM workflow.authorization_checks WHERE stage = 'Launch' AND result = 'LoginMismatch'
              AND configuration_version_id = '{v2.VersionId}' AND attempt_id = '{paused.LastAttemptId}'
            """));
        await run.Workflow.AnswerAsync(task.TaskId, paused.QuestionId, HumanAnswer.Stop);
        probe.Evidence = Key;
        Assert.Equal(WorkflowStatus.Stopped, (await run.CycleAsync(task.TaskId)).Status);
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM infrastructure.event_log"));
        Assert.Equal(2, probe.Requests.Count);
    }
}
