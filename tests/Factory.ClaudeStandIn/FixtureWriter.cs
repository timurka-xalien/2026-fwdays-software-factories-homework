using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

internal static class FixtureWriter
{
    internal static long StartStamp(Process writer)
    {
        if (OperatingSystem.IsWindows())
            return writer.StartTime.ToUniversalTime().ToFileTimeUtc();
        var stat = File.ReadAllText($"/proc/{writer.Id}/stat");
        return long.Parse(stat[(stat.LastIndexOf(')') + 2)..].Split(' ')[19]);
    }

    // Match the detached CLI. A hidden console can add a console host to the attempt job.
    internal static Process Start(Guid attempt)
    {
        var image = Environment.ProcessPath!;
        if (OperatingSystem.IsLinux())
            return Process.Start(new ProcessStartInfo(image)
            {
                UseShellExecute = false, ArgumentList = { "--fixture-writer", attempt.ToString("N") }
            }) ?? throw new IOException("Unable to start writer.");

        var command = new StringBuilder($"\"{image}\" --fixture-writer {attempt:N}");
        var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>() };
        // Inherit the query-only job handle so its name survives the CLI and controller.
        if (!CreateProcessW(image, command, 0, 0, true, 0x8, 0, null, ref startup, out var info))
            throw new Win32Exception();
        try { return Process.GetProcessById(info.Pid); }
        finally
        {
            CloseHandle(info.Thread);
            CloseHandle(info.Process);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Size;
        public nint Reserved, Desktop, Title;
        public int X, Y, Width, Height, Columns, Rows, Fill, Flags;
        public short ShowWindow, ReservedSize;
        public nint ReservedBytes, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo
    {
        public nint Process, Thread;
        public int Pid, ThreadId;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool CreateProcessW(string application, StringBuilder command, nint processAttributes,
        nint threadAttributes, bool inheritHandles, int flags, nint environment, string? directory,
        ref StartupInfo startup, out ProcessInfo process);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint handle);
}
