using System.Diagnostics;
using System.Text;

namespace Factory.Infrastructure.Local;

// ExitCode is null when the time limit ended the command.
public sealed record ProjectCommandResult(string Command, int? ExitCode, string Output)
{
    public bool Succeeded => ExitCode == 0;
}

// Commands a project configured, run on a project's files. Unlike LocalCommand they get a long, explicit
// time limit, the machine's tool environment and the user's Git configuration.
public static class ProjectCommand
{
    // Evidence keeps the end of the output, where test runners report what failed.
    private const int KeptOutput = 64 * 1024;

    // An allowlist, so the controller's own settings and database password are not inherited.
    private static readonly string[] Inherited =
    [
        "PATH", "PATHEXT", "ComSpec", "SystemRoot", "SystemDrive", "windir", "TEMP", "TMP", "TMPDIR",
        "HOME", "USERPROFILE", "HOMEDRIVE", "HOMEPATH", "APPDATA", "LOCALAPPDATA", "ProgramData",
        "ProgramFiles", "ProgramFiles(x86)", "ProgramW6432", "NUMBER_OF_PROCESSORS", "PROCESSOR_ARCHITECTURE",
        "USER", "USERNAME", "LANG", "LC_ALL", "DOTNET_ROOT", "NUGET_PACKAGES"
    ];

    // The shell of the operating system, as a CI script step would use it.
    public static Task<ProjectCommandResult> ShellAsync(string directory, string command, TimeSpan timeout,
        CancellationToken token)
    {
        var start = OperatingSystem.IsWindows()
            // cmd.exe has its own quoting. With /s it removes the outer quotes and keeps the rest as written.
            ? new ProcessStartInfo("cmd.exe", $"/d /s /c \"{command}\"")
            : new ProcessStartInfo("/bin/sh", ["-c", command]);
        return RunAsync(start, directory, command, timeout, token);
    }

    public static Task<ProjectCommandResult> ExecuteAsync(string directory, string executable, TimeSpan timeout,
        CancellationToken token, params string[] arguments)
        => RunAsync(new ProcessStartInfo(executable, arguments), directory,
            $"{executable} {string.Join(' ', arguments)}", timeout, token);

    private static async Task<ProjectCommandResult> RunAsync(ProcessStartInfo start, string directory,
        string command, TimeSpan timeout, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        start.WorkingDirectory = directory;
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.RedirectStandardInput = true;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.StandardOutputEncoding = Encoding.UTF8;
        start.StandardErrorEncoding = Encoding.UTF8;
        SetEnvironment(start);

        var output = new StringBuilder();
        using var process = Process.Start(start) ?? throw new IOException($"Could not start {start.FileName}.");
        process.StandardInput.Close();
        var drained = Task.WhenAll(KeepTailAsync(process.StandardOutput, output),
            KeepTailAsync(process.StandardError, output));
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(timeout);
        int? exitCode = null;
        try
        {
            await process.WaitForExitAsync(limit.Token);
            exitCode = process.ExitCode;
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
            token.ThrowIfCancellationRequested();
        }
        // A program the command left running can hold the pipes open. Its exit code is already known.
        await Task.WhenAny(drained, Task.Delay(TimeSpan.FromSeconds(5), token));
        lock (output)
            return new(command, exitCode, output.ToString());
    }

    // What a configured command, or an agent running such commands, gets instead of the controller's environment.
    public static Dictionary<string, string> ToolEnvironment()
    {
        var environment = new Dictionary<string, string>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var key in Inherited)
            if (Environment.GetEnvironmentVariable(key) is { } value)
                environment[key] = value;
        // Tools must neither wait for a person nor leave build servers holding the files.
        environment["CI"] = "true";
        environment["GIT_TERMINAL_PROMPT"] = "0";
        environment["GCM_INTERACTIVE"] = "never";
        environment["GIT_NO_REPLACE_OBJECTS"] = "1";
        environment["MSBUILDDISABLENODEREUSE"] = "1";
        environment["DOTNET_CLI_USE_MSBUILD_SERVER"] = "false";
        environment["UseSharedCompilation"] = "false";
        environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        environment["DOTNET_NOLOGO"] = "1";
        return environment;
    }

    private static void SetEnvironment(ProcessStartInfo start)
    {
        start.Environment.Clear();
        foreach (var (key, value) in ToolEnvironment())
            start.Environment[key] = value;
    }

    private static async Task KeepTailAsync(StreamReader reader, StringBuilder output)
    {
        var buffer = new char[4096];
        try
        {
            int count;
            while ((count = await reader.ReadAsync(buffer)) > 0)
                lock (output)
                {
                    output.Append(buffer, 0, count);
                    if (output.Length > KeptOutput)
                        output.Remove(0, output.Length - KeptOutput);
                }
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException)
        {
            // The pipe of an abandoned program closed with the process handle.
        }
    }
}
