using System.Diagnostics;
using System.Text.Json;
using Factory.Infrastructure.Local;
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
    // This process exits with CandidateChecked still in the Outbox.
    internal static async Task CheckKbdAsync(string connection, LocalRepository repository, Guid taskId)
    {
        await using var services = OpenServices(connection, new Kbd01Responses(), registerFirst: true);
        await using var scope = services.CreateAsyncScope();
        var run = new Run(scope.ServiceProvider);
        Assert.Equal(CheckVersions.TwoFileDotnetV1, run.Check.Versions);
        await run.Review.CheckAsync(repository, taskId);
    }

    private async Task CheckInNewProcessAsync(LocalRepository repository, Guid taskId)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            ArgumentList = { typeof(CandidateReviewTests).Assembly.Location, "--kbd-verify", repository.Root, taskId.ToString() },
            UseShellExecute = false,
            CreateNoWindow = true
        };
        start.Environment["FACTORY_RESTART_DATABASE"] = ConnectionString;
        using var child = Process.Start(start)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        try
        {
            await child.WaitForExitAsync(timeout.Token);
            Assert.Equal(0, child.ExitCode);
        }
        finally
        {
            if (!child.HasExited)
                child.Kill();
            await child.WaitForExitAsync();
        }
    }

    private static Task<string> CommitAnswersAsync(string directory, bool wholeLine)
    {
        Write(directory, Kbd01Responses.FileName, JsonSerializer.Serialize(Kbd01Responses.Answers(wholeLine)));
        return CommitAsync(directory, Kbd01Responses.FileName);
    }

    [PostgresFact]
    public async Task Kbd01_preserves_both_verdicts_across_process_exits_and_branch_moves()
    {
        using var fixture = new SyntheticRepository();
        await fixture.InitializeAsync();
        var repo = fixture.Repository;
        Guid taskId, first, second;
        string directory, broken, corrected, later;
        await using (var provider = OpenServices(ConnectionString, new Kbd01Responses()))
        await using (var scope = provider.CreateAsyncScope())
        {
            var run = new Run(scope.ServiceProvider);
            var task = await run.StartAsync(VerificationProfile.Kbd01PublicV1);
            taskId = task.TaskId;
            first = task.LastAttemptId!.Value;
            directory = await run.Workspace.OpenAsync(repo, taskId, fixture.BaseSha);
            broken = await CommitAnswersAsync(directory, wholeLine: true);
            Assert.Equal(broken, await run.Review.CaptureAsync(repo, taskId, first));
            // Advance the branch before verification so reading HEAD would pass the broken candidate.
            corrected = await CommitAnswersAsync(directory, wholeLine: false);
        }

        await using (var provider = OpenServices(ConnectionString, new Kbd01Responses(), registerFirst: true))
        await using (var scope = provider.CreateAsyncScope())
        {
            var run = new Run(scope.ServiceProvider);
            Assert.Equal(broken, await run.Review.CaptureAsync(repo, taskId, first));
            var saved = await run.Workflow.GetAsync(taskId);
            Assert.Equal("kbd-01-public/v1", saved!.RequirementsVersion);
            Assert.Equal("kbd-01-utf8/v1", saved.CheckerVersion);
            Assert.Null(await run.Verifier.FindAsync(first));
        }

        await CheckInNewProcessAsync(repo, taskId);
        VerificationReport rejected;
        await using (var provider = OpenServices(ConnectionString, new Kbd01Responses()))
        await using (var scope = provider.CreateAsyncScope())
        {
            var run = new Run(scope.ServiceProvider);
            Assert.Equal(WorkflowStatus.AwaitingVerification, (await run.Workflow.GetAsync(taskId))!.Status);
            await run.Review.CheckAsync(repo, taskId); // Replay before delivery.
            rejected = await run.ReportAsync(first);
            Assert.Equal(broken, rejected.CandidateSha);
            Assert.Equal(Verdict.Failed, rejected.Verdict);
            Assert.Equal("OutputMismatch", rejected.Reason);
            await run.DeliverAsync();
            Assert.Equal(WorkflowStatus.Ready, (await run.Workflow.GetAsync(taskId))!.Status);

            second = (await run.CompleteAsync(taskId)).LastAttemptId!.Value;
            Assert.Equal(corrected, await run.Review.CaptureAsync(repo, taskId, second));
            later = await CommitAnswersAsync(directory, wholeLine: true);
        }

        await CheckInNewProcessAsync(repo, taskId);
        await using var restarted = OpenServices(ConnectionString, new Kbd01Responses(), registerFirst: true);
        await using var fresh = restarted.CreateAsyncScope();
        var recovered = new Run(fresh.ServiceProvider);
        Assert.Equal(rejected, await recovered.ReportAsync(first));
        var passed = await recovered.ReportAsync(second);
        Assert.Equal(corrected, passed.CandidateSha);
        Assert.Equal(Verdict.Passed, passed.Verdict);
        Assert.Equal("ExactOutput", passed.Reason);
        Assert.NotEqual(rejected.EvidencePath, passed.EvidencePath);
        var failure = await ReadEvidenceAsync(recovered, rejected);
        Assert.Equal(2, failure.Count);
        Assert.Equal("Smoke", failure[0].Case);
        Assert.Equal(Verdict.Passed, failure[0].Verdict);
        Assert.Equal("PreservePrefix", failure[1].Case);
        Assert.Equal("Hello Привет"u8.ToArray(), failure[1].Expected);
        Assert.Equal("Руддщ Привет"u8.ToArray(), failure[1].Actual);
        var success = await ReadEvidenceAsync(recovered, passed);
        Assert.Equal(26, success.Count);
        Assert.All(success, observation => Assert.Equal(Verdict.Passed, observation.Verdict));
        Assert.Equal(failure[1].Expected, success[1].Actual);

        await recovered.DeliverAsync();
        var verified = await recovered.Workflow.GetAsync(taskId);
        Assert.Equal(WorkflowStatus.Verified, verified!.Status);
        Assert.Equal(corrected, verified.CandidateSha);
        Assert.Equal(later, await LocalRepository.GitAsync(directory, default, "rev-parse", "HEAD"));
        Assert.NotEqual(later, verified.CandidateSha);
        Assert.Empty(Directory.GetDirectories(Path.Combine(repo.Root, "checks")));
        Assert.Equal(2, Directory.GetFiles(Path.Combine(repo.Root, "evidence")).Length);
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM verification.reports"));
        Assert.Equal(2, await CountAsync("""
            SELECT count(*) FROM infrastructure.event_log e JOIN infrastructure.inbox i USING (message_id)
            WHERE e.event_type = 'CandidateChecked' AND i.handler_id = 'workflow.candidate-checked'
              AND e.payload->>'requirementsVersion' = 'kbd-01-public/v1'
              AND e.payload->>'checkerVersion' = 'kbd-01-utf8/v1'
            """));
        output.WriteLine($"B {broken} failed PreservePrefix. C {corrected} passed all 26. D {later} unverified.");
    }

    private static async Task<IReadOnlyList<CheckObservation>> ReadEvidenceAsync(Run run, VerificationReport report)
    {
        Assert.True(await run.Verifier.EvidenceIntactAsync(report));
        Assert.Equal("kbd-01-public/v1", report.RequirementsVersion);
        Assert.Equal("kbd-01-utf8/v1", report.CheckerVersion);
        var evidence = JsonSerializer.Deserialize<JsonElement>(await File.ReadAllBytesAsync(report.EvidencePath));
        Assert.Equal(new VerificationRequest(report.ProjectId, report.TaskId, report.AttemptId,
            report.ConfigurationVersionId, report.CandidateSha, new(report.RequirementsVersion, report.CheckerVersion)),
            evidence.GetProperty("request").Deserialize<VerificationRequest>());
        Assert.Equal(report.RequirementsVersion, evidence.GetProperty("RequirementsVersion").GetString());
        Assert.Equal(report.CheckerVersion, evidence.GetProperty("CheckerVersion").GetString());
        var result = evidence.GetProperty("result").Deserialize<CheckResult>()!;
        Assert.Equal(report.Verdict, result.Verdict);
        Assert.Equal(report.Reason, result.Reason);
        Assert.NotNull(result.Observations);
        Assert.Equal(report.Verdict, result.Observations[^1].Verdict);
        Assert.Equal(report.Reason, result.Observations[^1].Reason);
        return result.Observations;
    }

    [PostgresFact]
    public async Task Kbd01_unavailable_checkout_keeps_its_versions_and_rejects_replay_as_a_dotnet_build()
    {
        using var fixture = new SyntheticRepository();
        await fixture.InitializeAsync();
        var request = new VerificationRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            new string('a', 40), new("kbd-01-public/v1", "kbd-01-utf8/v1"));
        await using (var provider = OpenServices(ConnectionString, new Kbd01Responses()))
        await using (var scope = provider.CreateAsyncScope())
        {
            var verifier = new Run(scope.ServiceProvider).Verifier;
            var report = await verifier.VerifyAsync(fixture.Repository, request);
            Assert.Equal(Verdict.Inconclusive, report.Verdict);
            Assert.Equal("kbd-01-public/v1", report.RequirementsVersion);
            Assert.Equal("kbd-01-utf8/v1", report.CheckerVersion);
            Assert.True(await verifier.EvidenceIntactAsync(report));
        }

        await using var restarted = OpenServices();
        await using var fresh = restarted.CreateAsyncScope();
        var original = new Run(fresh.ServiceProvider);
        await Assert.ThrowsAsync<InvalidOperationException>(() => original.Verifier.VerifyAsync(fixture.Repository, request));
        await Assert.ThrowsAsync<InvalidOperationException>(() => original.Verifier.VerifyAsync(fixture.Repository,
            request with { Versions = CheckVersions.TwoFileDotnetV1 }));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM verification.reports"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM infrastructure.event_log WHERE event_type = 'CandidateChecked'"));
    }
}
