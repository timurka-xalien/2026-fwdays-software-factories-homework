namespace Factory.Module.Execution.Features.Cli;

// A reopened process can be observed through exit without access to its exit code.
internal abstract class CliProcess : IDisposable
{
    internal abstract int Pid { get; }
    internal abstract (long Created, string Image) Identity();
    internal abstract bool WaitForExit(int milliseconds);
    internal abstract int? ExitCode();
    internal abstract bool Stop();
    public abstract void Dispose();

    internal static CliProcess? Open(int pid) => OperatingSystem.IsLinux()
        ? LinuxAgent.Open(pid) : WindowsAgent.Open(pid);

    internal static StringComparison PathComparison => OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
}
