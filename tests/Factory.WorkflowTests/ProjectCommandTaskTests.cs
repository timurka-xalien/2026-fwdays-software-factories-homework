using System.Diagnostics;
using System.Text.Json;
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
    public async Task A_task_is_judged_by_the_commands_recorded_when_its_commit_was_captured()
    {
        using var fixture = new SyntheticRepository();
        await fixture.InitializeAsync();
        var repo = fixture.Repository;
        var sample = LanguageSample.Get("python");
        var working = await sample.CommitAsync(fixture);
        var source = new ProjectSource(repo.Owner, "main", sample.Setup, sample.Checks);
        await using var provider = OpenServices();
        await using var scope = provider.CreateAsyncScope();
        var run = new Run(scope.ServiceProvider);
        var task = await run.StartAsync(VerificationProfile.ProjectCommandsV1, source);
        var path = await run.Workspace.OpenAsync(repo, task.TaskId, working);
        Write(path, sample.SourceFile, sample.BrokenSource);
        var broken = await CommitAsync(path, sample.SourceFile);
        var attempt = task.LastAttemptId!.Value;
        await run.Review.CaptureAsync(repo, task.TaskId, attempt);

        // A later edit that would let anything pass must not change how the captured commit is judged.
        var projects = scope.ServiceProvider.GetRequiredService<IProjectRegistry>();
        var current = (await projects.GetCurrentAsync(task.ProjectId))!;
        await projects.UpdateSettingsAsync(task.ProjectId, current.VersionId,
            current.Settings with { Source = source with { Checks = ["exit 0"] } });
        await run.Review.CheckAsync(repo, task.TaskId);
        await run.DeliverAsync();

        var report = await run.ReportAsync(attempt);
        Assert.Equal(broken, report.CandidateSha);
        Assert.Equal(Verdict.Failed, report.Verdict);
        Assert.Equal(current.VersionId, report.ConfigurationVersionId);
        Assert.Equal(CheckVersions.ProjectCommandsV1.CheckerVersion, report.CheckerVersion);
        Assert.Contains("python -m unittest", await File.ReadAllTextAsync(report.EvidencePath));
        Assert.Equal(WorkflowStatus.Ready, (await run.Workflow.GetAsync(task.TaskId))!.Status);
        Assert.Empty(Directory.GetDirectories(Path.Combine(repo.Root, "checks")));
    }

    [PostgresFact]
    public async Task The_controller_commands_register_a_repository_and_judge_its_commits()
    {
        using var fixture = new SyntheticRepository();
        await fixture.InitializeAsync();
        var sample = LanguageSample.Get("python");
        await sample.CommitAsync(fixture);
        Write(fixture.Repository.Owner, sample.SourceFile, sample.BrokenSource);
        var broken = await CommitAsync(fixture.Repository.Owner, sample.SourceFile);
        await LocalGitAsync("branch", "defect", broken);
        await LocalGitAsync("reset", "--quiet", "--hard", "HEAD~1");
        var settings = Path.Combine(fixture.Repository.Root, "settings.json");
        await File.WriteAllTextAsync(settings, JsonSerializer.Serialize(new
        {
            name = "sample", repository = fixture.Repository.Owner, @base = "main", checks = sample.Checks
        }));

        var added = await ControllerAsync("project", "add", settings);
        Assert.True(added.ExitCode == 0, added.Error);
        var id = JsonDocument.Parse(added.Output).RootElement.GetProperty("projectId").GetString()!;

        var passed = await ControllerAsync("check", id);
        Assert.True(passed.ExitCode == 0, passed.Output + passed.Error);
        var failed = await ControllerAsync("check", id, "defect");
        Assert.True(failed.ExitCode == 1, failed.Output + failed.Error);
        Assert.Contains(broken, failed.Output);
        Assert.Contains("AssertionError", failed.Error);
        Assert.Equal(3, (await ControllerAsync("check", id, "no-such-branch")).ExitCode);
        Assert.Equal(2, (await ControllerAsync("check", Guid.NewGuid().ToString())).ExitCode);
        await File.WriteAllTextAsync(settings, """{ "name": "typo", "repository": "x", "base": "main", "check": [] }""");
        Assert.Equal(2, (await ControllerAsync("project", "add", settings)).ExitCode);
        output.WriteLine(failed.Output);

        Task<string> LocalGitAsync(params string[] arguments)
            => Infrastructure.Local.LocalRepository.GitAsync(fixture.Repository.Owner, default, arguments);

        async Task<(int ExitCode, string Output, string Error)> ControllerAsync(params string[] arguments)
        {
            var start = new ProcessStartInfo("dotnet")
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            start.ArgumentList.Add(typeof(Factory.Api.FactoryHost).Assembly.Location);
            foreach (var argument in arguments)
                start.ArgumentList.Add(argument);
            start.Environment["ConnectionStrings__Factory"] = ConnectionString;
            start.Environment["Factory__DataDirectory"] = Path.Combine(fixture.Repository.Root, "data");
            using var process = Process.Start(start)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            await process.WaitForExitAsync(limit.Token);
            return (process.ExitCode, await stdout, await stderr);
        }
    }
}
