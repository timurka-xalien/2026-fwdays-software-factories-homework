using System.Text.Json;
using Factory.Infrastructure.Messaging;
using Factory.Module.Projects.Contracts;
using Factory.Module.Verification.Contracts;
using Factory.Module.Workflow.Contracts;
using Factory.Tests;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Factory.WorkflowTests.SyntheticRepository;

namespace Factory.WorkflowTests;

public partial class CandidateReviewTests
{
    [PostgresFact]
    public async Task Project_verification_on_one_controller_gives_the_same_commit_two_independent_verdicts()
    {
        using var fixture = new SyntheticRepository();
        await fixture.InitializeAsync();
        var repo = fixture.Repository;
        await using var provider = OpenServices(ConnectionString, new Kbd01Responses());
        await using var scope = provider.CreateAsyncScope();
        var run = new Run(scope.ServiceProvider);
        var projects = scope.ServiceProvider.GetRequiredService<IProjectRegistry>();
        var dotnet = await run.StartAsync();
        var keyboard = await run.StartAsync(VerificationProfile.Kbd01PublicV1);
        var directory = await run.Workspace.OpenAsync(repo, dotnet.TaskId, fixture.BaseSha);
        Write(directory, "Program.cs", "System.Console.Write(\"ready\");");
        Write(directory, "Message.cs", "");
        Write(directory, Kbd01Responses.FileName, JsonSerializer.Serialize(Kbd01Responses.Answers(wholeLine: true)));
        var b = await CommitAsync(directory, "Program.cs", "Message.cs", Kbd01Responses.FileName);
        var other = await run.Workspace.OpenAsync(repo, keyboard.TaskId, b);
        var first = dotnet.LastAttemptId!.Value;
        var second = keyboard.LastAttemptId!.Value;
        Assert.Equal(b, await run.Review.CaptureAsync(repo, dotnet.TaskId, first));
        Assert.Equal(b, await run.Review.CaptureAsync(repo, keyboard.TaskId, second));

        var original = (await projects.GetCurrentAsync(keyboard.ProjectId))!;
        var edited = await projects.UpdateSettingsAsync(keyboard.ProjectId, original.VersionId,
            original.Settings with { Verification = VerificationProfile.TwoFileDotnetV1 });
        Assert.Equal(b, await run.Review.CaptureAsync(repo, keyboard.TaskId, second));
        await run.Review.CheckAsync(repo, keyboard.TaskId);
        await run.Review.CheckAsync(repo, dotnet.TaskId);
        await run.DeliverAsync();
        var passed = await run.ReportAsync(first);
        var rejected = await run.ReportAsync(second);
        Assert.Equal(b, passed.CandidateSha);
        Assert.Equal(b, rejected.CandidateSha);
        Assert.Equal(dotnet.StartVersionId, passed.ConfigurationVersionId);
        Assert.Equal("two-file-dotnet/v1", passed.CheckerVersion);
        Assert.Equal(Verdict.Passed, passed.Verdict);
        Assert.Equal(WorkflowStatus.Verified, (await run.Workflow.GetAsync(dotnet.TaskId))!.Status);
        Assert.Equal(original.VersionId, rejected.ConfigurationVersionId);
        Assert.Equal(Verdict.Failed, rejected.Verdict);
        Assert.Equal("PreservePrefix", (await ReadEvidenceAsync(run, rejected))[^1].Case);
        Assert.Equal(WorkflowStatus.Ready, (await run.Workflow.GetAsync(keyboard.TaskId))!.Status);

        // The next capture uses the edit. The defective keyboard response is still in C.
        var retry = await run.CompleteAsync(keyboard.TaskId);
        Write(other, "Message.cs", "// second candidate");
        var c = await CommitAsync(other, "Message.cs");
        var third = retry.LastAttemptId!.Value;
        Assert.Equal(c, await run.Review.CaptureAsync(repo, keyboard.TaskId, third));
        await run.Review.CheckAsync(repo, keyboard.TaskId);
        await run.DeliverAsync();
        var latest = await run.ReportAsync(third);
        Assert.Equal(edited.VersionId, latest.ConfigurationVersionId);
        Assert.Equal(passed.CheckerVersion, latest.CheckerVersion);
        Assert.Equal(passed.RequirementsVersion, latest.RequirementsVersion);
        Assert.Equal(Verdict.Passed, latest.Verdict);
        Assert.Equal(WorkflowStatus.Verified, (await run.Workflow.GetAsync(keyboard.TaskId))!.Status);
        Assert.Equal(rejected, await run.ReportAsync(second));
        output.WriteLine($"B {b} passed .NET and failed PreservePrefix. C {c} passed .NET only.");
    }
}

public partial class CliRehearsalTests
{
    [PostgresFact]
    public async Task Project_verification_at_reconciliation_controls_the_check_and_excludes_keyboard_repairs()
    {
        Write(directory, Kbd01Responses.FileName, JsonSerializer.Serialize(Kbd01Responses.Answers(wholeLine: true)));
        await CommitAsync(directory, Kbd01Responses.FileName);
        var b = await CompleteWriterAsync();
        await using var provider = CandidateReviewTests.OpenServices(ConnectionString, new Kbd01Responses(), registerFirst: true);
        await using var scope = provider.CreateAsyncScope();
        var controller = scope.ServiceProvider;
        var workflow = controller.GetRequiredService<ITaskWorkflow>();
        var projects = controller.GetRequiredService<IProjectRegistry>();
        var project = (await workflow.GetAsync(taskId))!.ProjectId;
        var original = (await projects.GetCurrentAsync(project))!;
        var keyboard = await projects.UpdateSettingsAsync(project, original.VersionId,
            original.Settings with { Verification = VerificationProfile.Kbd01PublicV1 });
        await controller.GetRequiredService<IOutboxDispatcher>().DispatchPendingAsync(default);
        var pending = (await workflow.GetAsync(taskId))!;
        Assert.Equal(b, pending.CandidateSha);
        Assert.Equal("kbd-01-utf8/v1", pending.CheckerVersion);
        await projects.UpdateSettingsAsync(project, keyboard.VersionId, original.Settings);
        await controller.GetRequiredService<ICandidateReview>().CheckRecoveredAsync();
        var report = await controller.GetRequiredService<ICandidateVerifier>().FindAsync(attemptId);
        Assert.Equal(keyboard.VersionId, report!.ConfigurationVersionId);
        Assert.Equal(Verdict.Failed, report.Verdict);
        Assert.Equal("OutputMismatch", report.Reason);
        Assert.Equal(WorkflowStatus.Ready, (await DeliverAsync()).Status);
        await controller.GetRequiredService<IContinuationDispatcher>().RunLocalRepairAsync(taskId, default);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.attempts"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.cli_runs"));
    }

    [PostgresFact]
    public async Task Project_verification_change_stops_dotnet_repair_before_registration_and_before_launch()
    {
        await QueueRepairAsync();
        await using var provider = CandidateReviewTests.OpenServices(ConnectionString, new Kbd01Responses());
        await using var scope = provider.CreateAsyncScope();
        var controller = scope.ServiceProvider;
        var workflow = controller.GetRequiredService<ITaskWorkflow>();
        var projects = controller.GetRequiredService<IProjectRegistry>();
        var dispatcher = controller.GetRequiredService<IContinuationDispatcher>();
        var project = (await workflow.GetAsync(taskId))!.ProjectId;
        var original = (await projects.GetCurrentAsync(project))!;
        var keyboard = original.Settings with { Verification = VerificationProfile.Kbd01PublicV1 };
        var edited = await projects.UpdateSettingsAsync(project, original.VersionId, keyboard);
        await dispatcher.RunLocalRepairAsync(taskId, default);
        var question = (await workflow.GetAsync(taskId))!;
        Assert.Equal(WorkflowStatus.WaitingForHuman, question.Status);
        Assert.Equal(QuestionKind.Configuration, question.Kind);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.attempts"));

        var restored = await projects.UpdateSettingsAsync(project, edited.VersionId, original.Settings);
        Assert.Equal(AnswerResult.Applied, await workflow.AnswerAsync(taskId, question.QuestionId, HumanAnswer.Recheck));
        await dispatcher.DispatchPendingAsync(default);
        var registered = (await workflow.GetAsync(taskId))!;
        Assert.Equal(WorkflowStatus.AwaitingOutcome, registered.Status);
        var changed = await projects.UpdateSettingsAsync(project, restored.VersionId, keyboard);
        await dispatcher.RunLocalRepairAsync(taskId, default);
        var paused = (await workflow.GetAsync(taskId))!;
        Assert.Equal(WorkflowStatus.WaitingForHuman, paused.Status);
        Assert.Equal(QuestionKind.Configuration, paused.Kind);
        Assert.NotEqual(question.QuestionId, paused.QuestionId);
        Assert.Equal(registered.LastAttemptId, paused.LastAttemptId);
        Assert.Equal(2, await CountAsync($"""
            SELECT count(*) FROM workflow.authorization_checks WHERE result = 'VerificationMismatch'
              AND ((stage = 'Registration' AND configuration_version_id = '{edited.VersionId}')
                OR (stage = 'Launch' AND configuration_version_id = '{changed.VersionId}'))
            """));
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM execution.attempts"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.cli_runs"));
    }
}
