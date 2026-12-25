using System.ComponentModel;
using System.Runtime.InteropServices;
using Factory.Module.Execution.Contracts;
using Microsoft.Win32.SafeHandles;

namespace Factory.Module.Execution.Features.Cli;

// A pidfd stays bound to the inspected process even if its numeric PID is later reused.
internal sealed class LinuxAgent(int pid, SafeFileHandle handle) : CliProcess
{
    internal override int Pid => pid;
    private (long Created, string Image)? identity;
    private Task<int?>? childExit;

    internal static LinuxAgent Launch(string image, string prompt, string directory, string logs, MockBillingRoute route)
    {
        LinuxSession.RecordScope(logs);
        // Probe support before starting a writer.
        using var probe = Open(Environment.ProcessId) ?? throw new IOException("Cannot inspect controller.");
        return Adopt(LinuxSpawn.Start(image, prompt, directory, logs, route), image);
    }

    // Takes over a child this controller has just spawned into its own session, and reaps it.
    internal static LinuxAgent Adopt(int child, string image)
    {
        LinuxAgent? agent = null;
        try
        {
            agent = Open(child) ?? throw new IOException("Lost child process.");
            var stat = LinuxSession.Read(child);
            if (stat.Session != child)
                throw new IOException("Missing attempt session.");
            // Successful posix_spawn has already executed the fixed apphost. It can exit before /proc is read.
            agent.identity = (stat.Start, image);
            return agent;
        }
        catch (Exception error) when (error is IOException or Win32Exception or UnauthorizedAccessException)
        {
            agent?.Dispose();
            throw new UnidentifiedChildException();
        }
        finally
        {
            // Only the original controller can reap this child. Keep reaping after monitor cancellation.
            var exit = Task.Run(() => Reap(child));
            if (agent != null)
                agent.childExit = exit;
        }
    }

    internal new static LinuxAgent? Open(int pid)
    {
        var fd = pidfd_open(pid, 0);
        if (fd >= 0)
            return new LinuxAgent(pid, new SafeFileHandle(fd, ownsHandle: true));
        var error = Marshal.GetLastPInvokeError();
        return error == 3 ? null : throw new Win32Exception(error); // ESRCH
    }

    internal override (long Created, string Image) Identity()
    {
        if (WaitForExit(0) && identity is { } saved)
            return saved;
        try
        {
            var stat = LinuxSession.Read(pid);
            var image = new FileInfo($"/proc/{pid}/exe").LinkTarget ?? throw new IOException("Missing image.");
            if (!WaitForExit(0))
                return (stat.Start, image);
        }
        catch (IOException) when (WaitForExit(0)) { }
        return identity ?? throw new IOException("Process exited during inspection.");
    }

    internal override bool WaitForExit(int milliseconds)
    {
        var pollFd = new PollFd { Fd = (int)handle.DangerousGetHandle(), Events = 1 }; // POLLIN
        int result;
        do { result = poll(ref pollFd, 1, milliseconds); }
        while (result < 0 && Marshal.GetLastPInvokeError() == 4); // EINTR
        if (result < 0 || (pollFd.Returned & ~17) != 0)
            throw new IOException("Unable to observe process.");
        return result > 0;
    }

    internal override int? ExitCode() => WaitForExit(0) ? childExit?.GetAwaiter().GetResult() : null;

    internal override bool Stop()
    {
        if (pidfd_send_signal(handle, 9, 0, 0) != 0) // SIGKILL to this verified process only
        {
            if (Marshal.GetLastPInvokeError() == 3 && WaitForExit(0))
                return false;
            throw new Win32Exception();
        }
        if (!WaitForExit(1000))
            throw new IOException("Stop unconfirmed.");
        return true;
    }

    public override void Dispose() => handle.Dispose();

    private static int? Reap(int child)
    {
        int result, status;
        do { result = waitpid(child, out status, 0); }
        while (result < 0 && Marshal.GetLastPInvokeError() == 4);
        return result == child && (status & 127) == 0 ? (status >> 8) & 255 : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd { public int Fd; public short Events, Returned; }

    [DllImport("libc", SetLastError = true)]
    private static extern int pidfd_open(int pid, uint flags);
    [DllImport("libc", SetLastError = true)]
    private static extern int pidfd_send_signal(SafeFileHandle fd, int signal, nint info, uint flags);
    [DllImport("libc", SetLastError = true)]
    private static extern int poll(ref PollFd fds, nuint count, int timeout);
    [DllImport("libc", SetLastError = true)]
    private static extern int waitpid(int pid, out int status, int flags);
}

internal sealed class UnidentifiedChildException : IOException;
