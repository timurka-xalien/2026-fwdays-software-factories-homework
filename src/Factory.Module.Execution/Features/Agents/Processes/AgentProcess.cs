namespace Factory.Module.Execution.Features.Agents.Processes;

// A process is the same one only while all three match, so a reused number is never touched.
// Scope is the Linux boot and PID namespace.
internal sealed record ProcessIdentity(int Pid, long Started, string? Scope);

// A running agent. It does not depend on the controller: its input and output are files, and it survives the
// controller stopping. Disposing this only releases the controller's hold on it.
internal abstract class AgentProcess : IDisposable
{
    internal const string InputFile = "stdin", OutputFile = "stdout", ErrorFile = "stderr";

    internal abstract ProcessIdentity Identity { get; }
    internal abstract bool HasExited { get; }
    // Null while running, and for a controller that did not start the agent.
    internal abstract int? ExitCode { get; }
    public abstract void Dispose();

    internal static AgentProcess Start(Guid runId, AgentLaunch launch, string directory, string logs)
    {
        File.WriteAllText(Path.Combine(logs, InputFile), launch.Input);
        if (OperatingSystem.IsWindows())
            return WindowsAgentProcess.Launch(runId, launch, directory, logs);
        if (OperatingSystem.IsLinux())
            return LinuxAgentProcess.Launch(launch, directory, logs);
        throw new PlatformNotSupportedException();
    }

    // Null when that process has ended.
    internal static AgentProcess? Find(Guid runId, ProcessIdentity identity) =>
        OperatingSystem.IsWindows() ? WindowsAgentProcess.Find(runId, identity) :
        OperatingSystem.IsLinux() ? LinuxAgentProcess.Find(identity) : throw new PlatformNotSupportedException();

    // Ends the agent and everything it started, whether or not the agent itself still runs.
    internal static void KillAll(Guid runId, ProcessIdentity? identity)
    {
        if (OperatingSystem.IsWindows())
            WindowsAgentProcess.KillAll(runId, identity);
        else if (OperatingSystem.IsLinux() && identity != null)
            LinuxAgentProcess.KillAll(identity);
    }
}
