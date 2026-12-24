using Factory.Infrastructure.Local;
using static Factory.Infrastructure.Local.LocalRepository;

namespace Factory.Module.Execution.Features.Cli;

// Only the push rehearsal may use a remote. Read the actual bare repository, never a tracking ref.
internal static class FixtureRemote
{
    internal static async Task<string?> ReadAsync(LocalRepository repository, Guid taskId, CancellationToken token)
    {
        var path = Path.Combine(repository.Root, "remote.git").Replace(Path.DirectorySeparatorChar, '/');
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint) ||
            await GitAsync(repository.Owner, token, "remote") != "fixture" ||
            await GitAsync(repository.Owner, token, "remote", "get-url", "--all", "fixture") != path ||
            await GitAsync(repository.Owner, token, "remote", "get-url", "--push", "--all", "fixture") != path ||
            await GitAsync(path, token, "--git-dir=.", "rev-parse", "--is-bare-repository") != "true")
            throw new IOException("Expected the dedicated bare fixture remote.");

        var branch = $"refs/heads/factory/{taskId:N}";
        var refs = await LocalCommand.RunAsync(path, "git", token, "--git-dir=.", "for-each-ref",
            "--format=%(refname) %(objectname) %(objecttype) %(symref)", branch);
        // Git can skip a broken ref with a warning and exit successfully.
        if (refs.ExitCode != 0 || refs.Error.Length != 0)
            throw new IOException("Could not inspect the remote task branch.");
        if (refs.Output.Length == 0)
            return null;
        if (refs.Output.TrimEnd('\r', '\n').Split(' ') is not [var name, var sha, "commit", ""] || name != branch)
            throw new IOException("Expected a direct task branch pointing to a commit.");
        RequireCommitId(sha);
        return sha;
    }
}
