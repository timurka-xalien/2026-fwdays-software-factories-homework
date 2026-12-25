using System.ComponentModel;
using Factory.Module.Execution.Persistence;

namespace Factory.Module.Execution.Features.Cli;

// Controlled fixture only. Every child inherits the CLI's fresh session. The writer never spawns.
internal static class LinuxSession
{
    internal static string Scope()
    {
        var ns = new FileInfo("/proc/self/ns/pid").LinkTarget ?? throw new IOException("Missing PID namespace.");
        return File.ReadAllText("/proc/sys/kernel/random/boot_id").Trim() + "/" + ns;
    }

    internal static void RecordScope(string logs) => File.WriteAllText(Path.Combine(logs, "linux-scope"), Scope());

    internal static bool SameScope(CliRun run) =>
        File.ReadAllText(Path.Combine(run.DirectoryPath, "linux-scope")) == Scope();

    // /proc/<pid>/stat fields 3, 4, 6 and 22. The executable name may contain spaces and parentheses.
    internal static (bool Exited, int Session, long Start, int Parent) Read(int pid)
    {
        var stat = File.ReadAllText($"/proc/{pid}/stat");
        var end = stat.LastIndexOf(')');
        if (end < 0 || end + 2 >= stat.Length)
            throw new IOException("Invalid process metadata.");
        var fields = stat[(end + 2)..].Split(' ');
        if (fields.Length < 20 || !int.TryParse(fields[1], out int parent) ||
            !int.TryParse(fields[3], out int session) || !long.TryParse(fields[19], out long start))
            throw new IOException("Invalid session or process start.");
        return (fields[0] is "Z" or "X", session, start, parent);
    }

    internal static bool ConfirmedEmpty(CliRun run)
    {
        try { return run.Pid is > 0 && EmptyExcept(run.Pid.Value); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    internal static bool EmptyExcept(int session, int? allowed = null)
    {
        foreach (var path in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(path), out var pid) || pid == allowed)
                continue;
            try
            {
                var stat = Read(pid);
                if (!stat.Exited && stat.Session == session)
                    return false;
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                // A process disappeared between enumeration and inspection.
            }
        }
        return true;
    }

    internal static CliState ObserveTool(CliRun run, int pid)
    {
        if (run.Pid is not > 0 || !SameScope(run))
            return CliState.ToolUncertain;
        var session = run.Pid.Value;
        using var tool = LinuxAgent.Open(pid);
        if (tool == null || tool.WaitForExit(0))
            return ConfirmEmpty();

        try
        {
            var identity = tool.Identity();
            var command = File.ReadAllText($"/proc/{pid}/cmdline");
            if (identity.Created != run.ToolCreationFileTime || identity.Image != ClaudeAdapter.Image ||
                Read(pid).Session != session || !EmptyExcept(session, pid) ||
                command != $"{ClaudeAdapter.Image}\0--fixture-writer\0{run.AttemptId:N}\0")
                return tool.WaitForExit(200) ? ConfirmEmpty() : CliState.ToolUncertain;

            if (DateTimeOffset.UtcNow < run.Deadline)
                return CliState.WaitingForTool;
            return ConfirmEmpty(tool.Stop());
        }
        catch (Exception error) when ((error is IOException or Win32Exception) && tool.WaitForExit(200))
        {
            return ConfirmEmpty();
        }

        CliState ConfirmEmpty(bool stopped = false)
        {
            if (!EmptyExcept(session))
                return CliState.ToolUncertain;
            return stopped ? CliState.ToolTimedOut : CliState.ToolExited;
        }
    }
}
