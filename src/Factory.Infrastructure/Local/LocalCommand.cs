using System.Diagnostics;
using System.Text;

namespace Factory.Infrastructure.Local;

public sealed record CommandResult(int ExitCode, string Output, string Error);

// Short-lived tools for controlled local fixtures only. Live agents need durable process supervision.
public static class LocalCommand
{
    public static Task<CommandResult> RunAsync(string directory, string executable,
        CancellationToken token, params string[] arguments)
        => RunAsync(directory, executable, userGitConfiguration: false, token, arguments);

    // The user's Git configuration applies when the factory must see files as the user's own tools do.
    public static async Task<CommandResult> RunAsync(string directory, string executable, bool userGitConfiguration,
        CancellationToken token, params string[] arguments)
    {
        token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        start.Environment.Clear();
        foreach (var key in new[] { "PATH", "SystemRoot", "TEMP", "TMP", "HOME", "USERPROFILE",
                     "LOCALAPPDATA", "APPDATA", "ProgramFiles", "DOTNET_ROOT" })
        {
            if (Environment.GetEnvironmentVariable(key) is { } value)
                start.Environment[key] = value;
        }
        if (!userGitConfiguration)
        {
            start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
            start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        }
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GIT_NO_REPLACE_OBJECTS"] = "1";
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["DOTNET_NOLOGO"] = "1";

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        using var process = Process.Start(start) ?? throw new IOException($"Could not start {executable}.");
        process.StandardInput.Close();
        // StreamReader would silently strip a UTF-8 BOM from candidate output.
        using var bytes = new MemoryStream();
        var output = process.StandardOutput.BaseStream.CopyToAsync(bytes, limit.Token);
        var error = process.StandardError.ReadToEndAsync(limit.Token);
        try
        {
            await process.WaitForExitAsync(limit.Token);
            await output;
            return new(process.ExitCode, Encoding.UTF8.GetString(bytes.ToArray()), await error);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            token.ThrowIfCancellationRequested();
            throw new TimeoutException($"{executable} exceeded the rehearsal timeout.");
        }
    }
}
