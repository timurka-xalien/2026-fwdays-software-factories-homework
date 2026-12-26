using Factory.Infrastructure.Local;
using Factory.Infrastructure.Messaging;
using Factory.Infrastructure.Persistence;
using Factory.Module.Execution;
using Factory.Module.Execution.Contracts;
using Factory.Module.Projects;
using Factory.Module.Projects.Contracts;
using Factory.Module.Verification;
using Factory.Module.Verification.Contracts;
using Factory.Module.Workflow;
using Factory.Module.Workflow.Contracts;
using Factory.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;
using static Factory.WorkflowTests.SyntheticRepository;

namespace Factory.WorkflowTests;

public partial class CandidateReviewTests(ITestOutputHelper output) : PostgresScenario
{
    private sealed class CompletedRunner : IAgentRunner
    {
        public AttemptOutcome Run(RegisteredAttempt attempt, MockBillingRoute route) => AttemptOutcome.Completed;
    }

    private ServiceProvider OpenServices() => OpenServices(ConnectionString);

    internal static ServiceProvider OpenServices(string connection, ISyntheticCheck? check = null, bool registerFirst = false)
    {
        var services = new ServiceCollection().AddInfrastructure(connection).AddProjects(connection)
            .AddExecution(connection).AddWorkflow(connection)
            .AddSingleton<IAgentRunner, CompletedRunner>();
        if (check != null && registerFirst)
            services.AddSingleton(check);
        services.AddVerification(connection);
        if (check != null && !registerFirst)
            services.AddSingleton(check);
        return services.BuildServiceProvider(validateScopes: true);
    }

    private sealed class Run(IServiceProvider services)
    {
        public IImplementationWorkspace Workspace => services.GetRequiredService<IImplementationWorkspace>();
        public ICandidateReview Review => services.GetRequiredService<ICandidateReview>();
        public ICandidateVerifier Verifier => services.GetRequiredService<ICandidateVerifier>();
        public ITaskWorkflow Workflow => services.GetRequiredService<ITaskWorkflow>();
        public ISyntheticCheck Check => services.GetRequiredService<ISyntheticCheck>();

        public async Task<TaskCheckpoint> StartAsync(VerificationProfile profile = VerificationProfile.TwoFileDotnetV1,
            ProjectSource? source = null)
        {
            var project = await services.GetRequiredService<IProjectRegistry>()
                .RegisterAsync(profile.ToString(), new ProjectSettings(2, Verification: profile, Source: source));
            var task = await Workflow.StartPausedAsync(project.ProjectId);
            Assert.Equal(AnswerResult.Applied,
                await Workflow.AnswerAsync(task.TaskId, task.QuestionId, HumanAnswer.Continue));
            return await CompleteAsync(task.TaskId);
        }

        public async Task<TaskCheckpoint> CompleteAsync(Guid taskId)
        {
            await services.GetRequiredService<IContinuationDispatcher>().DispatchPendingAsync(default);
            await services.GetRequiredService<IMockAttemptProcessor>().RunPendingAsync(default);
            await DeliverAsync();
            var task = Assert.IsType<TaskCheckpoint>(await Workflow.GetAsync(taskId));
            Assert.Equal(WorkflowStatus.MockCompleted, task.Status);
            Assert.Null(task.CandidateSha);
            return task;
        }

        public Task DeliverAsync() => services.GetRequiredService<IOutboxDispatcher>().DispatchPendingAsync(default);

        public async Task<VerificationReport> ReportAsync(Guid attemptId)
            => Assert.IsType<VerificationReport>(await Verifier.FindAsync(attemptId));
    }

    [PostgresFact]
    public async Task Dirty_build_passes_but_only_the_second_commit_contains_the_required_file()
    {
        using var fixture = new SyntheticRepository();
        await fixture.InitializeAsync();
        var repo = fixture.Repository;
        Guid taskId, first;
        string directory, broken;
        await using (var provider = OpenServices())
        await using (var scope = provider.CreateAsyncScope())
        {
            var run = new Run(scope.ServiceProvider);
            var task = await run.StartAsync();
            taskId = task.TaskId;
            first = task.LastAttemptId!.Value;
            directory = await run.Workspace.OpenAsync(repo, taskId, fixture.BaseSha);
            Write(directory, "Program.cs", "System.Console.Write(Message.Text);");
            Write(directory, "Message.cs", "static class Message { public const string Text = \"ready\"; }");
            broken = await CommitAsync(directory, "Program.cs");
            Assert.Equal("?? Message.cs", await LocalRepository.GitAsync(directory, default, "status", "--porcelain"));
            var local = await run.Check.RunAsync(directory);
            Assert.True(local.Verdict == Verdict.Passed, local.ToString());
            Assert.Null(await run.Verifier.FindAsync(first));
            Assert.Equal(broken, await run.Review.CaptureAsync(repo, taskId, first));
        }

        await using var restarted = OpenServices();
        await using var fresh = restarted.CreateAsyncScope();
        var recovered = new Run(fresh.ServiceProvider);
        Assert.Equal(WorkflowStatus.AwaitingVerification, (await recovered.Workflow.GetAsync(taskId))!.Status);
        await recovered.Review.CheckAsync(repo, taskId);
        await recovered.Review.CheckAsync(repo, taskId);
        var rejected = await recovered.ReportAsync(first);
        Assert.Equal(broken, rejected.CandidateSha);
        Assert.Equal(Verdict.Failed, rejected.Verdict);
        Assert.Equal("CompilationFailed", rejected.Reason);
        var evidence = await File.ReadAllTextAsync(rejected.EvidencePath);
        Assert.Contains("CS2001", evidence);
        Assert.Contains("Message.cs", evidence);
        Assert.Empty(Directory.GetDirectories(Path.Combine(repo.Root, "checks")));
        await recovered.DeliverAsync();
        Assert.Equal(WorkflowStatus.Ready, (await recovered.Workflow.GetAsync(taskId))!.Status);

        var retry = await recovered.CompleteAsync(taskId);
        Assert.Equal(directory, await recovered.Workspace.OpenAsync(repo, taskId, fixture.BaseSha));
        var second = retry.LastAttemptId!.Value;
        var repaired = await CommitAsync(directory, "Message.cs");
        Assert.NotEqual(broken, repaired);
        Assert.Equal(repaired, await recovered.Review.CaptureAsync(repo, taskId, second));
        // A later commit cannot replace the pinned input, even on a duplicate capture.
        Write(directory, "Message.cs", "this does not compile");
        var later = await CommitAsync(directory, "Message.cs");
        Assert.Equal(repaired, await recovered.Review.CaptureAsync(repo, taskId, second));
        await recovered.Review.CheckAsync(repo, taskId);
        await recovered.DeliverAsync();
        var passed = await recovered.ReportAsync(second);
        Assert.Equal(Verdict.Passed, passed.Verdict);
        Assert.Equal(repaired, passed.CandidateSha);
        Assert.Equal(rejected.RequirementsVersion, passed.RequirementsVersion);
        Assert.Equal(rejected.CheckerVersion, passed.CheckerVersion);
        Assert.NotEqual(rejected.EvidencePath, passed.EvidencePath);
        Assert.True(await recovered.Verifier.EvidenceIntactAsync(rejected));
        Assert.True(await recovered.Verifier.EvidenceIntactAsync(passed));
        var verified = await recovered.Workflow.GetAsync(taskId);
        Assert.Equal(WorkflowStatus.Verified, verified!.Status);
        Assert.Equal(repaired, verified.CandidateSha);
        Assert.NotEqual(later, verified.CandidateSha);
        Assert.Empty(Directory.GetDirectories(Path.Combine(repo.Root, "checks")));
        Assert.Equal(fixture.BaseSha, await LocalRepository.GitAsync(repo.Owner, default, "rev-parse", "HEAD"));
        Assert.Equal("", await LocalRepository.GitAsync(repo.Owner, default, "status", "--porcelain"));
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM verification.reports"));
        Assert.Equal(2, await CountAsync("""
            SELECT count(*) FROM infrastructure.event_log e JOIN infrastructure.inbox i USING (message_id)
            WHERE e.event_type = 'CandidateChecked' AND i.handler_id = 'workflow.candidate-checked'
            """));
        output.WriteLine($"{broken} rejected CS2001, {repaired} passed, {later} unverified");
    }

    [PostgresFact]
    public async Task Extra_newline_fails_even_when_the_program_exits_successfully()
    {
        using var fixture = new SyntheticRepository();
        await fixture.InitializeAsync();
        await using var provider = OpenServices();
        await using var scope = provider.CreateAsyncScope();
        var run = new Run(scope.ServiceProvider);
        var task = await run.StartAsync();
        var repo = fixture.Repository;
        var path = await run.Workspace.OpenAsync(repo, task.TaskId, fixture.BaseSha);
        Write(path, "Program.cs", "System.Console.WriteLine(\"ready\");");
        Write(path, "Message.cs", "");
        await CommitAsync(path, "Program.cs", "Message.cs");
        var attempt = task.LastAttemptId!.Value;
        await run.Review.CaptureAsync(repo, task.TaskId, attempt);
        await run.Review.CheckAsync(repo, task.TaskId);
        var report = await run.ReportAsync(attempt);
        Assert.Equal("OutputMismatch", report.Reason);
        Assert.Equal(Verdict.Failed, report.Verdict);
        await run.DeliverAsync();
        Assert.Equal(WorkflowStatus.Ready, (await run.Workflow.GetAsync(task.TaskId))!.Status);
    }

    [PostgresFact]
    public async Task Unavailable_commit_is_inconclusive_and_does_not_consume_a_retry()
    {
        using var fixture = new SyntheticRepository();
        await fixture.InitializeAsync();
        await using var provider = OpenServices();
        await using var scope = provider.CreateAsyncScope();
        var run = new Run(scope.ServiceProvider);
        var task = await run.StartAsync();
        var repo = fixture.Repository;
        var path = await run.Workspace.OpenAsync(repo, task.TaskId, fixture.BaseSha);
        Write(path, "Program.cs", "// a commit");
        await CommitAsync(path, "Program.cs");
        var attempt = task.LastAttemptId!.Value;
        await run.Review.CaptureAsync(repo, task.TaskId, attempt);
        using var unavailable = new SyntheticRepository();
        await unavailable.InitializeAsync();
        await run.Review.CheckAsync(unavailable.Repository, task.TaskId);
        Assert.Equal(Verdict.Inconclusive, (await run.ReportAsync(attempt)).Verdict);
        await run.DeliverAsync();
        Assert.Equal(WorkflowStatus.NeedsReview, (await run.Workflow.GetAsync(task.TaskId))!.Status);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM workflow.continuations"));
    }

    [PostgresFact]
    public async Task Publication_failure_keeps_the_checkout_and_damaged_evidence_blocks_a_pass()
    {
        using var fixture = new SyntheticRepository();
        await fixture.InitializeAsync();
        await using var provider = OpenServices();
        await using var scope = provider.CreateAsyncScope();
        var run = new Run(scope.ServiceProvider);
        var task = await run.StartAsync();
        var repo = fixture.Repository;
        var path = await run.Workspace.OpenAsync(repo, task.TaskId, fixture.BaseSha);
        Write(path, "Program.cs", "System.Console.Write(\"ready\");");
        Write(path, "Message.cs", "");
        await CommitAsync(path, "Program.cs", "Message.cs");
        var attempt = task.LastAttemptId!.Value;
        await run.Review.CaptureAsync(repo, task.TaskId, attempt);
        await ExecuteAsync("ALTER TABLE infrastructure.event_log ADD CONSTRAINT fail_report CHECK (event_type <> 'CandidateChecked')");
        await Assert.ThrowsAsync<DbUpdateException>(() => run.Review.CheckAsync(repo, task.TaskId));
        Assert.Null(await run.Verifier.FindAsync(attempt));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM infrastructure.outbox WHERE event_type = 'CandidateChecked'"));
        var retained = Assert.Single(Directory.GetDirectories(Path.Combine(repo.Root, "checks")));
        await ExecuteAsync("ALTER TABLE infrastructure.event_log DROP CONSTRAINT fail_report");
        await run.Review.CheckAsync(repo, task.TaskId);
        var report = await run.ReportAsync(attempt);
        Assert.Equal(Verdict.Passed, report.Verdict);
        Assert.Equal(retained, Assert.Single(Directory.GetDirectories(Path.Combine(repo.Root, "checks"))));
        await File.AppendAllTextAsync(report.EvidencePath, "modified");
        await run.DeliverAsync();
        Assert.Equal(WorkflowStatus.NeedsReview, (await run.Workflow.GetAsync(task.TaskId))!.Status);
    }
}
