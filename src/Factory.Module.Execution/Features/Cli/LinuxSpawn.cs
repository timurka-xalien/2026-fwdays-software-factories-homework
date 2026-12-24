using System.ComponentModel;
using System.Runtime.InteropServices;
using Factory.Module.Execution.Contracts;

namespace Factory.Module.Execution.Features.Cli;

// glibc on Linux. Create the session and install the capture files before executing the apphost.
internal static class LinuxSpawn
{
    internal static string[] EnvironmentFor(MockBillingRoute route) => [$"FACTORY_MOCK_ROUTE={route}"];

    internal static unsafe int Start(string image, string prompt, string directory, string logs, MockBillingRoute route)
    {
        using var input = File.OpenHandle(Path.Combine(logs, "stdin"), FileMode.CreateNew, FileAccess.ReadWrite);
        using var output = File.OpenHandle(Path.Combine(logs, "stdout"), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        using var error = File.OpenHandle(Path.Combine(logs, "stderr"), FileMode.CreateNew, FileAccess.Write, FileShare.Read);

        // Aligned storage for glibc posix_spawn_file_actions_t and posix_spawnattr_t (opaque to managed code).
        long* actions = stackalloc long[64];
        long* attributes = stackalloc long[64];
        Check(posix_spawn_file_actions_init(actions));
        try
        {
            Check(posix_spawn_file_actions_addchdir_np(actions, directory));
            Check(posix_spawn_file_actions_adddup2(actions, (int)input.DangerousGetHandle(), 0));
            Check(posix_spawn_file_actions_adddup2(actions, (int)output.DangerousGetHandle(), 1));
            Check(posix_spawn_file_actions_adddup2(actions, (int)error.DangerousGetHandle(), 2));
            Check(posix_spawnattr_init(attributes));
            try
            {
                const short newSession = 0x80; // POSIX_SPAWN_SETSID
                Check(posix_spawnattr_setflags(attributes, newSession));
                Check(posix_spawn(out var pid, image, actions, attributes,
                    [image, "-p", "--output-format", "stream-json", "--verbose", prompt, null],
                    [.. EnvironmentFor(route), null]));
                return pid;
            }
            finally { posix_spawnattr_destroy(attributes); }
        }
        finally { posix_spawn_file_actions_destroy(actions); }
    }

    private static void Check(int error)
    {
        if (error != 0)
            throw new Win32Exception(error);
    }

    [DllImport("libc")]
    private static extern unsafe int posix_spawn_file_actions_init(long* actions);
    [DllImport("libc")]
    private static extern unsafe int posix_spawn_file_actions_addchdir_np(long* actions, string directory);
    [DllImport("libc")]
    private static extern unsafe int posix_spawn_file_actions_adddup2(long* actions, int source, int target);
    [DllImport("libc")]
    private static extern unsafe int posix_spawn_file_actions_destroy(long* actions);
    [DllImport("libc")]
    private static extern unsafe int posix_spawnattr_init(long* attributes);
    [DllImport("libc")]
    private static extern unsafe int posix_spawnattr_setflags(long* attributes, short flags);
    [DllImport("libc")]
    private static extern unsafe int posix_spawnattr_destroy(long* attributes);
    [DllImport("libc")]
    private static extern unsafe int posix_spawn(out int pid, string path, long* actions, long* attributes,
        string?[] argv, string?[] envp);
}
