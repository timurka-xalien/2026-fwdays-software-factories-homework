using System.Text.Json;
using Factory.Infrastructure.Local;

namespace Factory.Module.Execution.Features.Cli;

// A complete, task-scoped query response in the temporary fixture. Only the stand-in writes it.
internal static class FixtureDrafts
{
    private sealed record PullRequest(int Number, string Repository, string Head, string Base, string Sha, string State);

    private static readonly JsonSerializerOptions Options = new() { AllowDuplicateProperties = false };

    internal static async Task<(bool Conflict, int? Number)> FindAsync(LocalRepository repository, Guid taskId,
        string? remoteSha, int? expectedNumber, CancellationToken token)
    {
        var path = Path.Combine(repository.Root, "pull-requests.json");
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Unexpected draft fixture location.");

        PullRequest[] requests;
        try
        {
            await using var stream = File.OpenRead(path);
            if (stream.Length > 65536)
                throw new IOException("Oversized draft fixture.");
            requests = await JsonSerializer.DeserializeAsync<PullRequest[]>(stream, Options, token)
                ?? throw new IOException("Missing draft query result.");
        }
        catch (JsonException error)
        {
            throw new IOException("Unreadable draft query result.", error);
        }

        if (requests.Length == 0)
            return (expectedNumber != null, null);
        var remote = Path.Combine(repository.Root, "remote.git").Replace(Path.DirectorySeparatorChar, '/');
        if (requests is not [{ Number: > 0, State: "OpenDraft", Base: "refs/heads/main" } draft] ||
            draft.Repository != remote || draft.Head != $"refs/heads/factory/{taskId:N}" ||
            remoteSha == null || draft.Sha != remoteSha ||
            (expectedNumber != null && draft.Number != expectedNumber))
            return (true, null);

        return (false, draft.Number);
    }
}
