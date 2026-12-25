using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Factory.Module.Execution.Features.Cli;

// Trusted Windows fixture. The job survives controller death while the process tree is alive.
internal static class WindowsJob
{
    private static string Name(Guid attempt) => $@"Global\Factory.Rehearsal.{attempt:N}";

    internal static SafeFileHandle Create(Guid attempt) => Create(Name(attempt));

    internal static SafeFileHandle Create(string name)
    {
        var job = CreateJobObjectW(0, name);
        var error = Marshal.GetLastPInvokeError();
        if (!job.IsInvalid && error != 183) // ERROR_ALREADY_EXISTS: never join a pre-existing group.
            return job;
        job.Dispose();
        throw new Win32Exception(error);
    }

    internal const int Query = 4, Terminate = 8; // JOB_OBJECT_QUERY, JOB_OBJECT_TERMINATE

    internal static SafeFileHandle? Open(Guid attempt, bool inherit = false) => Open(Name(attempt), Query, inherit);

    internal static SafeFileHandle? Open(string name, int access, bool inherit = false)
    {
        var job = OpenJobObjectW(access, inherit, name);
        if (!job.IsInvalid)
            return job;
        var error = Marshal.GetLastPInvokeError();
        job.Dispose();
        return error == 2 ? null : throw new Win32Exception(error);
    }

    internal static unsafe uint ActiveProcesses(SafeFileHandle job)
    {
        if (!QueryInformationJobObject(job, 1, out var accounting, sizeof(BasicAccounting), 0))
            throw new Win32Exception();
        return accounting.ActiveProcesses;
    }

    internal static void KillAll(SafeFileHandle job)
    {
        if (!TerminateJobObject(job, 1))
            throw new Win32Exception();
    }

    internal static bool Contains(SafeFileHandle job, SafeProcessHandle process)
    {
        if (!IsProcessInJob(process, job, out var member))
            throw new Win32Exception();
        return member;
    }

    // True when this process is in a job that ends whatever it starts once the job closes, with no way out.
    // `dotnet run` puts its program in such a job. Only the innermost job can be read.
    internal static bool OwnJobEndsChildren()
    {
        const int killOnClose = 0x2000, breakawayAllowed = 0x800 | 0x1000; // Asked for, or automatic
        return QueryInformationJobObject(0, 9, out ExtendedLimits limits, Marshal.SizeOf<ExtendedLimits>(), 0) &&
            (limits.Flags & killOnClose) != 0 && (limits.Flags & breakawayAllowed) == 0;
    }

    // JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public nuint MinimumWorkingSet, MaximumWorkingSet;
        public uint ActiveProcesses;
        public nuint Affinity;
        public uint PriorityClass, SchedulingClass;
        public ulong Reads, Writes, Others, ReadBytes, WrittenBytes, OtherBytes;
        public nuint ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool QueryInformationJobObject(nint job, int type, out ExtendedLimits info, int size,
        nint returned);

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicAccounting
    {
        public long UserTime, KernelTime, PeriodUserTime, PeriodKernelTime;
        public uint Faults, TotalProcesses, ActiveProcesses, TerminatedProcesses;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObjectW(nint attributes, string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle OpenJobObjectW(int access, bool inherit, string name);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool QueryInformationJobObject(SafeFileHandle job, int type,
        out BasicAccounting info, int size, nint returned);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateJobObject(SafeFileHandle job, int exitCode);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool IsProcessInJob(SafeProcessHandle process, SafeFileHandle job, out bool member);
}
