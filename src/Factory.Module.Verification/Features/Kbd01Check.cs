using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Factory.Module.Verification.Contracts;

namespace Factory.Module.Verification.Features;

// Public KBD-01 examples only. This probe has no candidate identity and cannot publish a verdict.
internal sealed class Kbd01Check(string executable, string[] arguments)
{
    internal sealed record Result(IReadOnlyList<CheckObservation> Observations)
    {
        public Verdict Verdict => Observations[^1].Verdict;
    }

    private static readonly (string Name, string Input, string Expected)[] Examples =
    [
        ("Smoke", "Ghbdtn", "Привет"),
        ("PreservePrefix", "Hello Ghbdtn", "Hello Привет"),
        ("Lowercase", "ghbdtn", "привет"),
        ("Reverse", "Руддщ", "Hello"),
        ("ReversePrefix", "Привет Руддщ", "Привет Hello"),
        ("LeadingComma", ",fyfy", "банан"),
        ("FinalSlash", "Ghbdtn/", "Привет."),
        ("NumberSign", "#", "№"),
        ("NumeroSign", "№", "#"),
        ("WholeStream", "Ghbdtn\r\nHello Ghbdtn\t\n", "Ghbdtn\r\nHello Привет\t\n"),
        ("TrailingWhitespace", "Hello\tGhbdtn/  \r\n", "Hello\tПривет.  \r\n"),
        ("RussianLast", "Ghbdtn мир", "Ghbdtn vbh"),
        ("EnglishLast", "Ghbdtn vbh", "Ghbdtn мир"),
        ("Mixed", "Gривет", "Пhbdtn"),
        ("MixedReverse", "Пhbdtn", "Gривет"),
        ("UnmappedLast", "Ghbdtn 😊", "Ghbdtn 😊"),
        ("UnmappedInside", "Gh😊bdtn", "Пр😊ивет"),
        ("Whitespace", " \t\r\n", " \t\r\n"),
        ("Empty", "", ""),
        ("FinalPeriod", "Привет.", "Ghbdtn/"),
        ("EnglishTie", "a.ф", "фюa"),
        ("RussianTie", "ф.a", "a/ф"),
        ("NearestLetter", "a..ф", "фю/a"),
        ("NoHint", "Hello ...", "Hello ..."),
        ("ToPeriod", "ю", "."),
        ("PeriodAlone", ".", ".")
    ];

    internal async Task<Result> RunAsync(CancellationToken token = default, TimeSpan? caseTimeout = null)
    {
        var observations = new List<CheckObservation>();
        foreach (var (name, input, expected) in Examples)
        {
            token.ThrowIfCancellationRequested();
            var bytes = Encoding.UTF8.GetBytes(expected);
            CheckObservation observation;
            try
            {
                observation = await ObserveAsync(name, Encoding.UTF8.GetBytes(input), bytes,
                    caseTimeout ?? TimeSpan.FromSeconds(15), token);
            }
            catch (Exception error) when (error is IOException or Win32Exception or UnauthorizedAccessException)
            {
                token.ThrowIfCancellationRequested();
                observation = new(name, Verdict.Inconclusive, "RunUnavailable", bytes);
            }
            observations.Add(observation);
            if (observation.Verdict != Verdict.Passed)
                break;
        }
        return new(observations);
    }

    // Only the trusted, childless test executable is used at this stage.
    private async Task<CheckObservation> ObserveAsync(string name, byte[] input, byte[] expected,
        TimeSpan timeout, CancellationToken token)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false)
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        start.Environment.Clear();
        foreach (var key in new[] { "SystemRoot", "DOTNET_ROOT" })
            if (Environment.GetEnvironmentVariable(key) is { } value)
                start.Environment[key] = value;

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(timeout);
        using var process = Process.Start(start) ?? throw new IOException("Cannot start the test executable.");
        var output = ReadOutputAsync(process.StandardOutput.BaseStream);
        var diagnostics = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        try
        {
            await process.StandardInput.BaseStream.WriteAsync(input, limit.Token);
            process.StandardInput.Close();
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return new(name, Verdict.Inconclusive, "TimedOut", expected);
        }
        finally
        {
            if (!process.HasExited)
                process.Kill();
            await process.WaitForExitAsync();
            await Task.WhenAll(output, diagnostics);
        }

        token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0)
            return new(name, Verdict.Inconclusive, "RunUnavailable", expected, ExitCode: process.ExitCode);

        var actual = await output;
        if (actual is null)
            return new(name, Verdict.Failed, "OutputTooLong", expected, ExitCode: 0);
        return actual.AsSpan().SequenceEqual(expected)
            ? new(name, Verdict.Passed, "ExactOutput", expected, actual, 0)
            : new(name, Verdict.Failed, "OutputMismatch", expected, actual, 0);
    }

    private static async Task<byte[]?> ReadOutputAsync(Stream stdout)
    {
        // All public answers fit in 256 bytes. Drain any excess so the child can still exit.
        var buffer = new byte[257];
        var count = await stdout.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false);
        if (count < buffer.Length)
            return buffer[..count];
        await stdout.CopyToAsync(Stream.Null);
        return null;
    }
}
