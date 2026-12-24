using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Factory.Module.Execution.Contracts;
using Microsoft.Win32.SafeHandles;

namespace Factory.Module.Execution.Features.Cli;

// Retain the same kernel object from inspection through any stop request. Never reopen by PID to kill.
internal sealed class WindowsAgent(SafeProcessHandle handle, int pid) : CliProcess
{
    internal override int Pid => pid;
    private (long Created, string Image)? verifiedIdentity;

    internal long CreationFileTime()
    {
        if (!GetProcessTimes(handle, out var created, out _, out _, out _))
            throw new Win32Exception();
        return created;
    }

    internal override (long Created, string Image) Identity()
    {
        // QueryFullProcessImageName can fail after exit. The open handle cannot switch to a new PID owner.
        if (verifiedIdentity is { } known)
            return known;
        var path = new StringBuilder(32768);
        var length = path.Capacity;
        var created = CreationFileTime();
        if (!QueryFullProcessImageNameW(handle, 0, path, ref length))
            throw new Win32Exception();
        verifiedIdentity = (created, path.ToString());
        return verifiedIdentity.Value;
    }

    internal new static WindowsAgent? Open(int pid)
    {
        const int rights = 0x100000 | 0x1000 | 1; // SYNCHRONIZE, QUERY_LIMITED_INFORMATION, TERMINATE
        var process = OpenProcess(rights, false, pid);
        if (!process.IsInvalid)
            return new WindowsAgent(process, pid);
        var error = Marshal.GetLastWin32Error();
        process.Dispose();
        return error == 87 ? null : throw new Win32Exception(error); // ERROR_INVALID_PARAMETER: PID gone
    }

    internal override bool WaitForExit(int milliseconds) => WaitForSingleObject(handle, milliseconds) switch
    {
        0 => true,
        258 => false, // WAIT_TIMEOUT
        _ => throw new Win32Exception()
    };

    internal override int? ExitCode()
    {
        if (!WaitForExit(0))
            return null;
        if (!GetExitCodeProcess(handle, out var code))
            throw new Win32Exception();
        return code;
    }

    internal override bool Stop()
    {
        if (TerminateProcess(handle, 1))
        {
            if (!WaitForExit(1000))
                throw new Win32Exception(1460); // Stop not confirmed.
            return true;
        }
        if (ExitCode() is not null)
            return false;
        throw new Win32Exception();
    }

    internal bool BelongsTo(SafeFileHandle job) => WindowsJob.Contains(job, handle);

    public override void Dispose() => handle.Dispose();

    // The owner selects the provider account. Only the mock billing method crosses this boundary.
    internal static string EnvironmentBlock(MockBillingRoute route) =>
        $"FACTORY_MOCK_ROUTE={route}\0SystemRoot={Environment.GetFolderPath(Environment.SpecialFolder.Windows)}\0\0";

    // The delegated fixture also inherits a query-only job handle to keep its name available across restarts.
    internal static unsafe WindowsAgent Launch(string image, string arguments, string directory, string logs, MockBillingRoute route, Guid? toolAttempt)
    {
        Directory.CreateDirectory(logs);
        using var input = File.OpenHandle(Path.Combine(logs, "stdin"), FileMode.CreateNew,
            FileAccess.ReadWrite, FileShare.Inheritable);
        using var output = File.OpenHandle(Path.Combine(logs, "stdout"), FileMode.CreateNew,
            FileAccess.Write, FileShare.Read | FileShare.Inheritable);
        using var error = File.OpenHandle(Path.Combine(logs, "stderr"), FileMode.CreateNew,
            FileAccess.Write, FileShare.Read | FileShare.Inheritable);

        using var job = toolAttempt is Guid id ? WindowsJob.Create(id) : null;
        using var query = toolAttempt is Guid attempt
            ? WindowsJob.Open(attempt, inherit: true) ?? throw new IOException("Attempt job unavailable.") : null;
        nint* handles = stackalloc nint[]
        {
            input.DangerousGetHandle(), output.DangerousGetHandle(), error.DangerousGetHandle(),
            query?.DangerousGetHandle() ?? 0
        };
        nuint count = query == null ? 3u : 4u;
        nuint bytes = 0;
        InitializeProcThreadAttributeList(0, 2, 0, ref bytes);
        var list = Marshal.AllocHGlobal(checked((int)bytes));
        var initialized = false;
        try
        {
            const int handleList = 0x20002, childPolicy = 0x2000E, jobList = 0x2000D;
            int noChildren = 1;
            var jobHandle = job?.DangerousGetHandle() ?? 0;
            initialized = InitializeProcThreadAttributeList(list, 2, 0, ref bytes);
            if (!initialized ||
                !UpdateProcThreadAttribute(list, 0, handleList, handles, count * (nuint)IntPtr.Size, null, null) ||
                !(job == null
                    ? UpdateProcThreadAttribute(list, 0, childPolicy, &noChildren, sizeof(int), null, null)
                    : UpdateProcThreadAttribute(list, 0, jobList, &jobHandle, (nuint)IntPtr.Size, null, null)))
                throw new Win32Exception();

            var startup = new StartupInfoEx
            {
                Size = sizeof(StartupInfoEx), Flags = 0x100, // STARTF_USESTDHANDLES
                Input = handles[0], Output = handles[1], Error = handles[2], Attributes = list
            };
            const int flags = 0x8 | 0x80000 | 0x400; // detached console, extended startup, Unicode environment
            var command = new StringBuilder($"\"{image}\" {arguments}");
            fixed (char* block = EnvironmentBlock(route))
            {
                if (!CreateProcessW(image, command, 0, 0, true, flags, block, directory, ref startup, out var info))
                    throw new Win32Exception();
                CloseHandle(info.Thread);
                return new WindowsAgent(new SafeProcessHandle(info.Process, true), info.Pid);
            }
        }
        finally
        {
            if (initialized)
                DeleteProcThreadAttributeList(list);
            Marshal.FreeHGlobal(list);
        }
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
    private static extern SafeProcessHandle OpenProcess(int access, bool inherit, int id);
    [DllImport(Kernel, SetLastError = true)]
    private static extern bool GetProcessTimes(SafeProcessHandle process, out long created, out long exit,
        out long kernelTime, out long userTime);
    [DllImport(Kernel, SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, int flags, StringBuilder path, ref int length);
    [DllImport(Kernel, SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeProcessHandle handle, int milliseconds);
    [DllImport(Kernel, SetLastError = true)]
    private static extern bool GetExitCodeProcess(SafeProcessHandle process, out int code);
    [DllImport(Kernel, SetLastError = true)]
    private static extern bool TerminateProcess(SafeProcessHandle process, int exitCode);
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
