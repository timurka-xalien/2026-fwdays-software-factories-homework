namespace Factory.Infrastructure.Local;

// The rehearsal supplies a trusted, dedicated parent directory with an "owner" checkout.
public sealed class LocalRepository
{
    public LocalRepository(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        Root = Path.GetFullPath(directory);
        if (!Directory.Exists(Path.Combine(Owner, ".git")))
            throw new ArgumentException("Expected a standalone Git checkout under owner.", nameof(directory));
    }

    public string Root { get; }
    public string Owner => Path.Combine(Root, "owner");

    public static void RequireCommitId(string sha)
    {
        if (sha is not { Length: 40 or 64 } || !sha.All(char.IsAsciiHexDigitLower))
            throw new ArgumentException("A full lowercase commit SHA is required.", nameof(sha));
    }

    public static async Task<string> GitAsync(string directory, CancellationToken token, params string[] arguments)
    {
        var result = await LocalCommand.RunAsync(directory, "git", token, arguments);
        if (result.ExitCode != 0)
            throw new IOException($"Git {arguments[0]} failed. {result.Error}");
        return result.Output.TrimEnd('\r', '\n');
    }

    // A branch name means the source's branch, which a fresh clone holds under origin/.
    public static async Task<string?> FindCommitAsync(string directory, string revision, CancellationToken token)
    {
        foreach (var name in new[] { $"origin/{revision}", revision })
        {
            var found = await LocalCommand.RunAsync(directory, "git", token,
                "rev-parse", "--verify", "--quiet", "--end-of-options", name + "^{commit}");
            if (found.ExitCode == 0)
                return found.Output.Trim();
        }
        return null;
    }

    public async Task ValidateWorktreeAsync(string directory, CancellationToken token)
    {
        var root = await GitAsync(directory, token, "rev-parse", "--show-toplevel");
        var common = await GitAsync(directory, token, "rev-parse", "--path-format=absolute", "--git-common-dir");
        if (Path.GetRelativePath(directory, root) != "." ||
            Path.GetRelativePath(Path.Combine(Owner, ".git"), common) != "." ||
            File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Unexpected Git worktree or repository.");
    }
}
