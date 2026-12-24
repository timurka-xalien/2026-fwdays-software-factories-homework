using System.Text.Json;

internal static class FixturePullRequests
{
    private sealed record PullRequest(int Number, string Repository, string Head, string Base, string Sha, string State);

    // One fixture per task. The PR service persists independently of the controller's acknowledgement.
    internal static void OpenOrUpdate(string root, string remote, string branch, string sha, int? expectedNumber)
    {
        var path = Path.Combine(root, "pull-requests.json");
        var requests = JsonSerializer.Deserialize<PullRequest[]>(File.ReadAllText(path));
        var request = requests switch
        {
            [] when expectedNumber == null => new PullRequest(42, remote, branch, "refs/heads/main", sha, "OpenDraft"),
            [{ State: "OpenDraft", Base: "refs/heads/main" } existing]
                when existing.Repository == remote && existing.Head == branch &&
                     existing.Number == expectedNumber => existing with { Sha = sha },
            _ => null
        };
        if (request == null)
            return; // A changed identity needs reconciliation. Never replace a vanished draft.
        var temp = path + ".tmp";
        using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
        {
            JsonSerializer.Serialize(file, new[] { request });
            file.Flush(flushToDisk: true);
        }
        File.Move(temp, path, overwrite: true);
    }
}
