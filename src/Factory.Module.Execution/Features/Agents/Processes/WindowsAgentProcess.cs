using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Factory.Module.Execution.Features.Cli;
using Microsoft.Win32.SafeHandles;

namespace Factory.Module.Execution.Features.Agents.Processes;

// The agent runs in its own job object, which its children join. Nothing closes the job when the controller
// ends, and the agent holds a handle to it, so a later controller can find it by name and end all of it.
internal sealed class WindowsAgentProcess(WindowsAgent process, long started, SafeFileHandle? job) : AgentProcess
{
    private static string JobName(Guid runId) => $@"Global\Factory.Agent.{runId:N}";

    internal override ProcessIdentity Identity => new(process.Pid, started, null);
    internal override bool HasExited => process.WaitForExit(0);
    internal override int? ExitCode => process.ExitCode();

    public override void Dispose()
    {
        process.Dispose();
        job?.Dispose();
    }

    internal static new WindowsAgentProcess? Find(Guid runId, ProcessIdentity identity)
    {
        WindowsAgent? process;
        try { process = WindowsAgent.Open(identity.Pid); }
        // The number now belongs to a process of another user.
        catch (Win32Exception error) when (error.NativeErrorCode == 5) { return null; }
        if (process == null)
            return null;
        if (process.CreationFileTime() != identity.Started)
        {
            process.Dispose();
            return null;
        }
        return new(process, identity.Started, WindowsJob.Open(JobName(runId), WindowsJob.Query));
    }

    internal static new void KillAll(Guid runId, ProcessIdentity? identity)
    {
        using (var job = WindowsJob.Open(JobName(runId), WindowsJob.Query | WindowsJob.Terminate))
        {
            if (job != null)
            {
                WindowsJob.KillAll(job);
                for (var wait = 0; WindowsJob.ActiveProcesses(job) != 0; wait++)
                {
                    if (wait == 100)
                        throw new IOException("Some of the agent's processes did not stop.");
                    Thread.Sleep(50);
                }
                return;
            }
        }
        // Without the job only the agent itself can be identified.
        if (identity != null)
        {
            using var found = Find(runId, identity);
            if (found is { HasExited: false })
                found.Stop();
        }
    }

    private void Stop() => process.Stop();

    internal static unsafe WindowsAgentProcess Launch(Guid runId, AgentLaunch launch, string directory, string logs)
    {
        using var input = File.OpenHandle(Path.Combine(logs, InputFile), FileMode.Open, FileAccess.Read,
            FileShare.Read | FileShare.Inheritable);
        using var output = File.OpenHandle(Path.Combine(logs, OutputFile), FileMode.CreateNew, FileAccess.Write,
            FileShare.Read | FileShare.Inheritable);
        using var error = File.OpenHandle(Path.Combine(logs, ErrorFile), FileMode.CreateNew, FileAccess.Write,
            FileShare.Read | FileShare.Inheritable);

        var job = WindowsJob.Create(JobName(runId));
        var started = false;
        var list = nint.Zero;
        var initialized = false;
        try
        {
            using var held = WindowsJob.Open(JobName(runId), WindowsJob.Query, inherit: true)
                ?? throw new IOException("The agent's job is unavailable.");
            nint* handles = stackalloc nint[]
            {
                input.DangerousGetHandle(), output.DangerousGetHandle(), error.DangerousGetHandle(),
                held.DangerousGetHandle()
            };
            nuint bytes = 0;
            InitializeProcThreadAttributeList(0, 2, 0, ref bytes);
            list = Marshal.AllocHGlobal(checked((int)bytes));
            const int handleList = 0x20002, jobList = 0x2000D;
            var jobHandle = job.DangerousGetHandle();
            initialized = InitializeProcThreadAttributeList(list, 2, 0, ref bytes);
            if (!initialized ||
                !UpdateProcThreadAttribute(list, 0, handleList, handles, 4 * (nuint)IntPtr.Size, null, null) ||
                !UpdateProcThreadAttribute(list, 0, jobList, &jobHandle, (nuint)IntPtr.Size, null, null))
                throw new Win32Exception();

            var startup = new StartupInfoEx
            {
                Size = sizeof(StartupInfoEx), Flags = 0x100, // STARTF_USESTDHANDLES
                Input = handles[0], Output = handles[1], Error = handles[2], Attributes = list
            };
            // A hidden console that the agent's tools share, in its own group so Ctrl+C here does not reach it.
            const int flags = 0x08000000 | 0x200 | 0x80000 | 0x400, breakAway = 0x01000000;
            var command = string.Join(' ', new[] { launch.Executable }.Concat(launch.Arguments).Select(Quote));
            var environment = string.Concat(launch.Environment.OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase)
                .Select(e => $"{e.Key}={e.Value}\0")) + "\0";
            fixed (char* block = environment)
            {
                ProcessInfo info;
                // Leave a job that would end the agent with the controller, where that job allows it.
                if (!CreateProcessW(launch.Executable, new StringBuilder(command), 0, 0, true, flags | breakAway, block,
                        directory, ref startup, out info) &&
                    (Marshal.GetLastWin32Error() != 5 || !CreateProcessW(launch.Executable, new StringBuilder(command),
                        0, 0, true, flags, block, directory, ref startup, out info)))
                    throw new Win32Exception();
                CloseHandle(info.Thread);
                var process = new WindowsAgent(new SafeProcessHandle(info.Process, true), info.Pid);
                started = true;
                return new(process, process.CreationFileTime(), job);
            }
        }
        finally
        {
            if (initialized)
                DeleteProcThreadAttributeList(list);
            if (list != 0)
                Marshal.FreeHGlobal(list);
            if (!started)
                job.Dispose();
        }
    }

    // The rules the C runtime uses to split a command line.
    private static string Quote(string argument)
    {
        if (argument.Length > 0 && argument.AsSpan().IndexOfAny(" \t\r\n\v\"") < 0)
            return argument;
        var quoted = new StringBuilder("\"");
        var slashes = 0;
        foreach (var character in argument)
        {
            if (character == '\\')
            {
                slashes++;
                continue;
            }
            quoted.Append('\\', character == '"' ? slashes * 2 + 1 : slashes).Append(character);
            slashes = 0;
        }
        return quoted.Append('\\', slashes * 2).Append('"').ToString();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx
    {
        public int Size;
        public nint Reserved, Desktop, Title;
        public int X, Y, Width, Height, Columns, Rows, Fill, Flags;
        public short ShowWindow, ReservedSize;
        public nint ReservedBytes, Input, Output, Error, Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo
    {
        public nint Process, Thread;
        public int Pid, ThreadId;
    }

    private const string Kernel = "kernel32.dll";

    [DllImport(Kernel, SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(nint list, int count, int flags, ref nuint size);
    [DllImport(Kernel, SetLastError = true)]
    private static extern unsafe bool UpdateProcThreadAttribute(nint list, int flags, nint key, void* value,
        nuint size, void* old, void* returned);
    [DllImport(Kernel)]
    private static extern void DeleteProcThreadAttributeList(nint list);
    [DllImport(Kernel, SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern unsafe bool CreateProcessW(string application, StringBuilder command, nint processAttributes,
        nint threadAttributes, bool inheritHandles, int flags, char* environment, string directory,
        ref StartupInfoEx startup, out ProcessInfo process);
    [DllImport(Kernel)]
    private static extern bool CloseHandle(nint handle);
}
