using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Factory.Module.Execution.Features.Cli;

// Trusted Windows fixture. The job survives controller death while the process tree is alive.
internal static class WindowsJob
{
    private static string Name(Guid attempt) => $@"Global\Factory.Rehearsal.{attempt:N}";

    internal static SafeFileHandle Create(Guid attempt)
    {
        var job = CreateJobObjectW(0, Name(attempt));
        var error = Marshal.GetLastPInvokeError();
        if (!job.IsInvalid && error != 183) // ERROR_ALREADY_EXISTS: never join a pre-existing group.
            return job;
        job.Dispose();
        throw new Win32Exception(error);
    }

    internal static SafeFileHandle? Open(Guid attempt, bool inherit = false)
    {
        var job = OpenJobObjectW(4, inherit, Name(attempt)); // JOB_OBJECT_QUERY only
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

    internal static bool Contains(SafeFileHandle job, SafeProcessHandle process)
    {
        if (!IsProcessInJob(process, job, out var member))
            throw new Win32Exception();
        return member;
    }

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
    private static extern bool IsProcessInJob(SafeProcessHandle process, SafeFileHandle job, out bool member);
}
