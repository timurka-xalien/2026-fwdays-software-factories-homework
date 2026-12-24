using System.Diagnostics;
using Factory.Module.Execution.Contracts;

namespace Factory.Module.Execution.Features.Cli;

internal sealed class ClaudePreflight : IClaudePreflight
{
    private static readonly ClaudePreflightReport Unavailable = new(ClaudeLogin.Unknown, ClaudeFinding.Unavailable);

    public async Task<ClaudePreflightReport> InspectAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux())
            return Unavailable;

        DirectoryInfo? directory = null;
        try
        {
            var inputs = ClaudeInputs.Current();
            directory = Directory.CreateTempSubdirectory("factory-status-");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(10));
            using var process = Process.Start(StatusCommand(directory.FullName));
            if (process == null)
                return Unavailable;
            try
            {
                process.StandardInput.Close();
                var stderr = process.StandardError.BaseStream.CopyToAsync(Stream.Null, deadline.Token);
                var output = new byte[ClaudeStatus.MaxBytes + 1];
                var count = await process.StandardOutput.BaseStream.ReadAtLeastAsync(output, output.Length,
                    throwOnEndOfStream: false, deadline.Token).AsTask().WaitAsync(deadline.Token);
                if (count > ClaudeStatus.MaxBytes)
                    return new(ClaudeLogin.Unknown, ClaudeFinding.InvalidStatus);

                await process.WaitForExitAsync(deadline.Token);
                await stderr.WaitAsync(deadline.Token);
                return ClaudeStatus.Interpret(process.ExitCode, output.AsMemory(0, count), inputs, DateTimeOffset.UtcNow);
            }
            finally
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception)
        {
            // CLI failures can contain private paths or identity data. Never propagate their text.
            cancellationToken.ThrowIfCancellationRequested();
            return Unavailable;
        }
        finally
        {
            try { directory?.Delete(); }
            catch (IOException) { } // Never remove unexpected files.
            catch (UnauthorizedAccessException) { }
        }
    }

    internal static ProcessStartInfo StatusCommand(string directory)
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!Path.IsPathFullyQualified(profile))
            throw new InvalidOperationException();

        var command = new ProcessStartInfo(Path.Combine(profile, ".local", "bin", OperatingSystem.IsWindows() ? "claude.exe" : "claude"))
        {
            WorkingDirectory = directory,
            ArgumentList = { "--setting-sources", "user", "auth", "status", "--json" },
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        command.Environment.Clear();
        if (OperatingSystem.IsLinux())
            command.Environment["HOME"] = profile;
        else
        {
            foreach (var name in new[] { "SystemRoot", "APPDATA", "LOCALAPPDATA", "TEMP", "TMP" })
                if (Environment.GetEnvironmentVariable(name) is { } value)
                    command.Environment[name] = value;
            command.Environment["USERPROFILE"] = profile;
        }
        command.Environment["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"] = "1";
        return command;
    }
}
