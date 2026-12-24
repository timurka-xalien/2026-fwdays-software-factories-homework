using Factory.Infrastructure.Persistence;
using Factory.Module.Execution;
using Factory.Module.Execution.Contracts;
using Factory.Module.Projects;
using Factory.Module.Verification;
using Factory.Module.Workflow;
using Factory.Module.Workflow.Contracts;
using Factory.Tests;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Factory.WorkflowTests;

public partial class CliRehearsalTests
{
    private sealed class CredentialProbe : IMockBillingProbe
    {
        internal bool KeyConfigured { get; set; } = true;
        internal int Reads { get; private set; }

        public Task<MockBillingEvidence?> ReadAsync(MockSubscription subscription, CancellationToken token)
        {
            Reads++;
            return Task.FromResult<MockBillingEvidence?>(new(subscription, MockLogin.Subscription,
                SubscriptionConfigured: true, ApiKeyConfigured: KeyConfigured));
        }
    }

    [PostgresFact]
    public async Task A_second_credential_after_registration_prevents_CLI_launch_until_one_successful_recheck()
    {
        var probe = new CredentialProbe();
        await using var provider = new ServiceCollection().AddInfrastructure(ConnectionString)
            .AddProjects(ConnectionString).AddExecution(ConnectionString).AddVerification(ConnectionString).AddWorkflow(ConnectionString)
            .AddSingleton<IMockBillingProbe>(probe).BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        var workflow = scope.ServiceProvider.GetRequiredService<ITaskWorkflow>();
        var cli = scope.ServiceProvider.GetRequiredService<ICliRehearsal>();
        Task LaunchAsync() => cli.RunCandidateAsync(attemptId, fixture.Repository, DateTimeOffset.UtcNow.AddMinutes(1), default);

        await LaunchAsync();
        var paused = (await workflow.GetAsync(taskId))!;
        Assert.Equal(QuestionKind.Configuration, paused.Kind);
        Assert.Equal(attemptId, paused.LastAttemptId);
        Assert.Contains("Both a subscription and an API key", paused.Question);
        probe.KeyConfigured = false;
        await LaunchAsync();
        Assert.Equal(1, probe.Reads);
        Assert.False(Directory.Exists(Logs));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM execution.cli_runs"));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM infrastructure.event_log"));

        Assert.Equal(AnswerResult.Applied, await workflow.AnswerAsync(taskId, paused.QuestionId, HumanAnswer.Recheck));
        Assert.Equal(AnswerResult.AlreadyResolved, await workflow.AnswerAsync(taskId, paused.QuestionId, HumanAnswer.Recheck));
        await LaunchAsync();
        Assert.Equal(2, probe.Reads);
        var request = ReadLog(Path.Combine(Logs, "request.json"));
        Assert.Contains("\"Billing\":\"Subscription\"", request);
        Assert.Contains("\"route\":\"Subscription\"", ReadLog(Path.Combine(Logs, "stdout")));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.attempts"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.cli_runs WHERE recovery = 'Candidate'"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM infrastructure.event_log"));
    }
}
