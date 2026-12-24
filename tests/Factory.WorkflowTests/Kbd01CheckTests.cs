using System.Text;
using Factory.Module.Verification.Contracts;
using Factory.Module.Verification.Features;
using Xunit;
using Xunit.Abstractions;

namespace Factory.WorkflowTests;

public class Kbd01CheckTests(ITestOutputHelper log)
{
    private static Kbd01Check Probe(string fixture) =>
        new("dotnet", [typeof(Kbd01CheckTests).Assembly.Location, "--kbd-response", fixture]);

    [Fact]
    public async Task Whole_line_response_passes_smoke_but_fails_prefix_then_correct_responses_pass()
    {
        var broken = await Probe("whole-line").RunAsync();
        Assert.Equal(Verdict.Failed, broken.Verdict);
        Assert.Collection(broken.Observations, smoke =>
        {
            Assert.Equal("Smoke", smoke.Case);
            Assert.Equal(Verdict.Passed, smoke.Verdict);
            Assert.Equal("Привет"u8.ToArray(), smoke.Actual);
            log.WriteLine("Smoke passed for Ghbdtn → Привет.");
        }, prefix =>
        {
            Assert.Equal("PreservePrefix", prefix.Case);
            Assert.Equal("OutputMismatch", prefix.Reason);
            Assert.Equal("Hello Привет"u8.ToArray(), prefix.Expected);
            Assert.Equal("Руддщ Привет"u8.ToArray(), prefix.Actual);
            log.WriteLine($"Prefix failed. Expected {Encoding.UTF8.GetString(prefix.Expected)}, received {Encoding.UTF8.GetString(prefix.Actual!)}.");
        });

        var correct = await Probe("correct").RunAsync();
        Assert.All(correct.Observations, o => Assert.Equal(Verdict.Passed, o.Verdict));
        Assert.Equal(26, correct.Observations.Select(o => o.Case).Distinct().Count());
        Assert.Equal("Hello Привет"u8.ToArray(), correct.Observations[1].Actual);
        Assert.Empty(correct.Observations.Single(o => o.Case == "Empty").Actual!);
        log.WriteLine($"{CheckVersions.Kbd01PublicV1}. All {correct.Observations.Count} fixed responses passed.");
    }

    [Theory]
    [InlineData("bom", "Smoke")]
    [InlineData("newline", "Smoke")]
    [InlineData("invalid", "Smoke")]
    [InlineData("normalize", "WholeStream")]
    [InlineData("trim", "TrailingWhitespace")]
    public async Task Byte_changes_fail_even_when_a_text_reader_might_hide_them(string fixture, string name)
    {
        var result = await Probe(fixture).RunAsync();
        var last = result.Observations[^1];
        Assert.Equal(Verdict.Failed, result.Verdict);
        Assert.Equal(name, last.Case);
        Assert.Equal("OutputMismatch", last.Reason);
        Assert.NotEqual(last.Expected, last.Actual);
    }

    [Fact]
    public async Task Excess_stdout_is_drained_without_retaining_it()
    {
        var result = await Probe("excess").RunAsync();
        Assert.Equal(Verdict.Failed, result.Verdict);
        var observation = Assert.Single(result.Observations);
        Assert.Equal("OutputTooLong", observation.Reason);
        Assert.Null(observation.Actual);
    }

    [Fact]
    public async Task Missing_executable_gives_no_product_verdict()
    {
        var result = await new Kbd01Check(Path.Combine(AppContext.BaseDirectory, "missing-kbd"), []).RunAsync();
        Assert.Equal(Verdict.Inconclusive, result.Verdict);
        Assert.Equal("RunUnavailable", Assert.Single(result.Observations).Reason);
    }

    [Fact]
    public async Task Even_exact_stdout_cannot_pass_after_a_nonzero_exit()
    {
        var result = await Probe("nonzero").RunAsync();
        Assert.Equal(Verdict.Inconclusive, result.Verdict);
        Assert.Equal(7, Assert.Single(result.Observations).ExitCode);
    }

    [Fact]
    public async Task Deadline_is_inconclusive_and_controller_cancellation_propagates()
    {
        var probe = Probe("stall");
        var result = await probe.RunAsync(caseTimeout: TimeSpan.FromSeconds(1));
        Assert.Equal(Verdict.Inconclusive, result.Verdict);
        Assert.Equal("TimedOut", Assert.Single(result.Observations).Reason);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => probe.RunAsync(stop.Token));
    }
}
