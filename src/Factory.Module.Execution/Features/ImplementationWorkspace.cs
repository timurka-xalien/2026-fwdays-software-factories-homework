using Factory.Infrastructure.Local;
using Factory.Module.Execution.Contracts;
using static Factory.Infrastructure.Local.LocalRepository;

namespace Factory.Module.Execution.Features;

internal sealed class ImplementationWorkspace : IImplementationWorkspace
{
    private static string DirectoryFor(LocalRepository repository, Guid taskId)
        => Path.Combine(repository.Root, $"implementation-{taskId:N}");

    public async Task<string> OpenAsync(LocalRepository repository, Guid taskId, string baseSha,
        CancellationToken token)
    {
        RequireCommitId(baseSha);
        var directory = DirectoryFor(repository, taskId);
        if (!Directory.Exists(directory))
            await GitAsync(repository.Owner, token, "worktree", "add", "-b", $"factory/{taskId:N}", directory, baseSha);

        var head = await ReadHeadAsync(repository, taskId, token);
        await GitAsync(directory, token, "merge-base", "--is-ancestor", baseSha, head);
        return directory;
    }

    public async Task<string> ReadHeadAsync(LocalRepository repository, Guid taskId, CancellationToken token)
    {
        var directory = DirectoryFor(repository, taskId);
        await repository.ValidateWorktreeAsync(directory, token);
        if (await GitAsync(directory, token, "symbolic-ref", "HEAD") != $"refs/heads/factory/{taskId:N}")
            throw new IOException("The implementation branch no longer belongs to this task.");
        return await GitAsync(directory, token, "rev-parse", "HEAD");
    }
}
