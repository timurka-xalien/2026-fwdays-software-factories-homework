using System.ComponentModel;
using System.Security.Cryptography;
using System.Text.Json;
using Factory.Infrastructure.Local;
using Factory.Module.Verification.Contracts;
using Microsoft.Extensions.Logging;
using static Factory.Infrastructure.Local.LocalRepository;

namespace Factory.Module.Verification.Features;

// Exit code 0 of every command means passed. Anything else, including a timeout, means failed.
// No verdict is given only when the factory could not get the commit to the point of running a command.
internal sealed class ProjectCheck(ILogger<ProjectCheck> logger) : ICommitCheck
{
    public async Task<CommitCheckReport> CheckAsync(CommitCheckRequest request, CancellationToken token)
    {
        var id = Guid.NewGuid().ToString("N");
        var data = Path.GetFullPath(request.DataDirectory);
        var directory = Path.Combine(data, "checks", id);
        var (sha, result) = await RunAsync(request.Repository, request.Revision, request.Commands, directory, token);

        var path = Path.Combine(data, "evidence", id + ".json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { request, commitSha = sha, result });
        await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            await file.WriteAsync(bytes, token);
            file.Flush(flushToDisk: true);
        }
        Remove(directory);
        return new(sha, result, path, Convert.ToHexString(SHA256.HashData(bytes)));
    }

    // Leaves the directory in place, so the caller can save the evidence before removing it.
    public async Task<(string? Sha, CheckResult Result)> RunAsync(string repository, string revision,
        CheckCommands commands, string directory, CancellationToken token)
    {
        string? sha = null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(directory)!);
            // The user's Git configuration applies here only, so saved credentials work for a private remote.
            var clone = await ProjectCommand.ExecuteAsync(Path.GetDirectoryName(directory)!, "git",
                commands.CommandTimeout, token, "clone", "--quiet", "--no-checkout", "--no-hardlinks", "--",
                repository, directory);
            if (!clone.Succeeded)
                return (null, new(Verdict.Inconclusive, "RepositoryUnavailable") { Steps = [clone] });

            sha = await FindCommitAsync(directory, revision, token);
            if (sha == null)
                return (null, new(Verdict.Inconclusive, "CommitUnavailable"));
            await GitAsync(directory, token, "checkout", "--quiet", "--detach", sha);
            return (sha, await RunCommandsAsync(directory, commands, token));
        }
        catch (Exception error) when (error is IOException or Win32Exception or TimeoutException or UnauthorizedAccessException)
        {
            return (sha, new(Verdict.Inconclusive, error.GetType().Name));
        }
    }

    public void Remove(string directory)
    {
        try
        {
            LocalDirectory.Delete(directory);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Could not remove the check copy {Directory}. {Error}", directory, error.Message);
        }
    }

    private static async Task<CheckResult> RunCommandsAsync(string directory, CheckCommands commands,
        CancellationToken token)
    {
        var steps = new List<ProjectCommandResult>();
        string? failed = null;
        if (commands.Setup != null)
        {
            var setup = await ProjectCommand.ShellAsync(directory, commands.Setup, commands.CommandTimeout, token);
            steps.Add(setup);
            if (!setup.Succeeded)
                return new(Verdict.Failed, setup.ExitCode == null ? "TimedOut" : "SetupFailed") { Steps = steps };
        }
        foreach (var command in commands.Checks)
        {
            var step = await ProjectCommand.ShellAsync(directory, command, commands.CommandTimeout, token);
            steps.Add(step);
            if (!step.Succeeded)
            {
                failed ??= step.ExitCode == null ? "TimedOut" : "CheckFailed";
                if (!commands.RunAll)
                    break;
            }
        }
        if (failed != null)
            return new(Verdict.Failed, failed) { Steps = steps };
        // Nothing failed, but nothing was checked either.
        if (commands.Checks.Count == 0)
            return new(Verdict.Inconclusive, "NoChecks") { Steps = steps };

        // Recorded, not judged: restore and code generation may rewrite committed files, as they do in CI.
        var changed = await LocalCommand.RunAsync(directory, "git", token,
            "status", "--porcelain", "--untracked-files=no");
        return new(Verdict.Passed, "ChecksPassed")
        {
            Steps = steps,
            ModifiedFiles = changed.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
        };
    }
}
