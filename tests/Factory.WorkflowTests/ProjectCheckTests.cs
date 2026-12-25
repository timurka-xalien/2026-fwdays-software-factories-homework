using System.Diagnostics;
using System.Security.Cryptography;
using Factory.Module.Verification;
using Factory.Module.Verification.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;
using static Factory.Infrastructure.Local.LocalRepository;
using static Factory.WorkflowTests.SyntheticRepository;

namespace Factory.WorkflowTests;

// Real shells and toolchains on a disposable repository. Needs Git, .NET, Node.js 23.6 or later and Python.
public sealed class ProjectCheckTests(ITestOutputHelper output) : IAsyncLifetime
{
    private readonly SyntheticRepository fixture = new();
    private readonly ServiceProvider services = new ServiceCollection().AddLogging().AddVerification(null)
        .BuildServiceProvider();
    private string data = null!;

    public async Task InitializeAsync()
    {
        await fixture.InitializeAsync();
        data = Path.Combine(fixture.Repository.Root, "data");
    }

    public async Task DisposeAsync()
    {
        await services.DisposeAsync();
        fixture.Dispose();
    }

    private Task<CommitCheckReport> CheckAsync(string revision, string? setup, TimeSpan? timeout,
        params string[] checks)
        => services.GetRequiredService<ICommitCheck>().CheckAsync(new CommitCheckRequest(Guid.NewGuid(),
            Guid.NewGuid(), fixture.Repository.Owner, revision,
            new CheckCommands(setup, checks, timeout ?? TimeSpan.FromMinutes(3)), data));

    private void AssertNoCopyIsLeft() => Assert.Empty(Directory.GetDirectories(Path.Combine(data, "checks")));

    [Theory]
    [InlineData("csharp")]
    [InlineData("typescript")]
    [InlineData("python")]
    public async Task The_same_code_passes_a_working_commit_and_fails_a_broken_one(string language)
    {
        var sample = LanguageSample.Get(language);
        var working = await sample.CommitAsync(fixture);
        Write(fixture.Repository.Owner, sample.SourceFile, sample.BrokenSource);
        var broken = await CommitAsync(fixture.Repository.Owner, sample.SourceFile);

        var passed = await CheckAsync(working, sample.Setup, null, sample.Checks);
        var failed = await CheckAsync(broken, sample.Setup, null, sample.Checks);
        foreach (var report in new[] { passed, failed })
            output.WriteLine($"{language} {report.CommitSha} {report.Result.Verdict} {report.Result.Reason}\n" +
                report.Result.Steps![^1].Output);

        Assert.Equal(Verdict.Passed, passed.Result.Verdict);
        Assert.Equal(working, passed.CommitSha);
        Assert.Empty(passed.Result.ModifiedFiles!);
        Assert.Equal(Verdict.Failed, failed.Result.Verdict);
        Assert.Equal("CheckFailed", failed.Result.Reason);
        Assert.Equal(broken, failed.CommitSha);
        Assert.Equal(failed.EvidenceSha256,
            Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(failed.EvidencePath))));
        Assert.Equal("", await GitAsync(fixture.Repository.Owner, default, "status", "--porcelain"));
        AssertNoCopyIsLeft();
    }

    [Fact]
    public async Task A_branch_name_means_the_branch_of_the_repository()
    {
        await GitAsync(fixture.Repository.Owner, default, "switch", "--quiet", "-c", "feature");
        Write(fixture.Repository.Owner, "extra.txt", "feature only");
        var feature = await CommitAsync(fixture.Repository.Owner, "extra.txt");
        await GitAsync(fixture.Repository.Owner, default, "switch", "--quiet", "main");

        Assert.Equal(fixture.BaseSha, (await CheckAsync("main", null, null, "git rev-parse HEAD")).CommitSha);
        Assert.Equal(feature, (await CheckAsync("feature", null, null, "git rev-parse HEAD")).CommitSha);
    }

    [Theory]
    [InlineData("exit 1", null, "SetupFailed")]
    [InlineData(null, "exit 7", "CheckFailed")]
    [InlineData(null, "this-program-does-not-exist", "CheckFailed")]
    public async Task Any_nonzero_exit_fails_and_later_commands_do_not_run(string? setup, string? check, string reason)
    {
        var report = await CheckAsync("main", setup, null, check ?? "exit 0", "echo never");

        Assert.Equal(Verdict.Failed, report.Result.Verdict);
        Assert.Equal(reason, report.Result.Reason);
        Assert.Single(report.Result.Steps!);
        AssertNoCopyIsLeft();
    }

    [Fact]
    public async Task A_command_over_its_time_limit_fails()
    {
        var sleep = OperatingSystem.IsWindows() ? "ping -n 60 127.0.0.1" : "sleep 60";
        var clock = Stopwatch.StartNew();

        var report = await CheckAsync("main", null, TimeSpan.FromSeconds(3), sleep);

        Assert.Equal(Verdict.Failed, report.Result.Verdict);
        Assert.Equal("TimedOut", report.Result.Reason);
        Assert.Null(report.Result.Steps![0].ExitCode);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), clock.Elapsed.ToString());
        AssertNoCopyIsLeft();
    }

    [Fact]
    public async Task A_program_left_running_does_not_delay_the_verdict()
    {
        // Started from another folder, so that the disposable copy can still be removed on Windows.
        var background = OperatingSystem.IsWindows()
            ? "cd /d %SystemRoot% && start /b ping -n 20 127.0.0.1"
            : "cd /tmp && { sleep 20 & }";
        var clock = Stopwatch.StartNew();

        var report = await CheckAsync("main", null, null, background);

        Assert.Equal(Verdict.Passed, report.Result.Verdict);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15), clock.Elapsed.ToString());
        AssertNoCopyIsLeft();
    }

    [Fact]
    public async Task Build_output_is_allowed_and_rewritten_committed_files_are_recorded()
    {
        var report = await CheckAsync("main", "mkdir node_modules", null,
            "echo built> output.txt", "echo rewritten> note.txt");

        Assert.Equal(Verdict.Passed, report.Result.Verdict);
        Assert.Equal([" M note.txt"], report.Result.ModifiedFiles!);
        AssertNoCopyIsLeft();
    }

    [Fact]
    public async Task Commands_do_not_inherit_the_controllers_environment()
    {
        const string name = "FACTORY_TEST_SECRET";
        Environment.SetEnvironmentVariable(name, "do-not-leak");
        try
        {
            var print = OperatingSystem.IsWindows() ? "set" : "env";
            var report = await CheckAsync("main", null, null, print);

            var printed = report.Result.Steps![0].Output;
            Assert.Contains("CI=true", printed);
            Assert.DoesNotContain("do-not-leak", printed);
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, null);
        }
    }

    [Fact]
    public async Task An_unknown_commit_or_repository_gives_no_verdict()
    {
        var unknown = await CheckAsync(new string('a', 40), null, null, "exit 0");
        Assert.Equal(Verdict.Inconclusive, unknown.Result.Verdict);
        Assert.Equal("CommitUnavailable", unknown.Result.Reason);
        Assert.Null(unknown.CommitSha);

        var missing = await services.GetRequiredService<ICommitCheck>().CheckAsync(new CommitCheckRequest(
            Guid.NewGuid(), Guid.NewGuid(), Path.Combine(data, "no-repository"), "main",
            new CheckCommands(null, ["exit 0"], TimeSpan.FromMinutes(1)), data));
        Assert.Equal(Verdict.Inconclusive, missing.Result.Verdict);
        Assert.Equal("RepositoryUnavailable", missing.Result.Reason);
        AssertNoCopyIsLeft();
    }
}
