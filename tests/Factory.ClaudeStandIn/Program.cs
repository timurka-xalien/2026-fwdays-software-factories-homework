using System.Diagnostics;
using System.Text.Json;
using LibGit2Sharp;

// Offline executable. Only the test host deploys it.
if (args is ["--sleep", var milliseconds])
{
    await Task.Delay(int.Parse(milliseconds));
    return 0;
}
// Launched the way the factory launches Claude Code.
if (args.Contains("--session-id"))
    return await ScriptedAgent.RunAsync(args);

if (Environment.GetEnvironmentVariable("PGPASSWORD") != null || !File.Exists("note.txt"))
    return 2;

var route = Environment.GetEnvironmentVariable("FACTORY_MOCK_ROUTE");
if (route is not ("Subscription" or "ApiKey") ||
    Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY") != null ||
    Environment.GetEnvironmentVariable("CLAUDE_CODE_OAUTH_TOKEN") != null)
    return 2;

if (args is ["--fixture-writer", var attempt] && Guid.TryParseExact(attempt, "N", out var writerAttempt))
{
    // One bounded, trusted writer. No shell, external command, or descendants.
    File.WriteAllText("tool-ready", writerAttempt.ToString("N"));
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
    while (!File.Exists("finish-tool"))
    {
        if (timeout.IsCancellationRequested)
            return 3;
        await Task.Delay(50);
    }
    WriteCandidate(writerAttempt, Environment.GetEnvironmentVariable("FACTORY_FIXTURE_REPAIR"));
    return 0;
}

if (args is not ["-p", "--output-format", "stream-json", "--verbose", var prompt])
    return 2;

string? feedback = null;
if (prompt.Split(". Repair commit ") is [var original, var repair])
{
    prompt = original;
    feedback = repair;
}

const string toolPrefix = "Delegate the synthetic fixture for attempt ";
if (prompt.StartsWith(toolPrefix, StringComparison.Ordinal) &&
    Guid.TryParseExact(prompt[toolPrefix.Length..], "N", out var toolAttempt))
{
    Environment.SetEnvironmentVariable("FACTORY_FIXTURE_REPAIR", feedback);
    using var writer = FixtureWriter.Start(toolAttempt);
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        type = "system", subtype = "init", route, attempt = toolAttempt,
        toolPid = writer.Id, toolCreated = FixtureWriter.StartStamp(writer)
    }));
    Console.Out.Flush();
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    while (File.Exists("hold") && !File.Exists("release") && !timeout.IsCancellationRequested)
        await Task.Delay(50);
    return 4; // Leave the writer alive after the CLI exits.
}

const string pushPrefix = "Push the synthetic fixture for attempt ";
const string draftPrefix = "Prepare the synthetic draft for attempt ";
var draft = prompt.StartsWith(draftPrefix, StringComparison.Ordinal);
int? expectedDraft = null;
if (draft && prompt.Split(" using PR ") is [var instruction, var numberText])
{
    if (!int.TryParse(numberText, out var number) || number <= 0)
        return 2;
    expectedDraft = number;
    prompt = instruction;
}
var push = draft || prompt.StartsWith(pushPrefix, StringComparison.Ordinal);
var prefix = draft ? draftPrefix : push ? pushPrefix : "Prepare the synthetic fixture for attempt ";
var candidate = prompt.StartsWith(prefix, StringComparison.Ordinal);
Guid attemptId = default;
if (candidate ? !Guid.TryParseExact(prompt[prefix.Length..], "N", out attemptId)
              : prompt != "Inspect the synthetic fixture.")
    return 2;

// In push mode the controller can die after the remote update but before any result record.
if (push)
{
    WriteCandidate(attemptId, feedback);
    if (!File.Exists("skip-push") && !File.Exists("edits-only"))
    {
        using var repo = new Repository(Environment.CurrentDirectory);
        var worktree = new DirectoryInfo(Environment.CurrentDirectory);
        var remote = repo.Network.Remotes.Single();
        var path = Path.Combine(worktree.Parent!.FullName, "remote.git").Replace(Path.DirectorySeparatorChar, '/');
        if (remote.Name != "fixture" || remote.Url != path || (remote.PushUrl != null && remote.PushUrl != path) ||
            File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint) ||
            !worktree.Name.StartsWith("implementation-", StringComparison.Ordinal) ||
            !Guid.TryParseExact(worktree.Name["implementation-".Length..], "N", out var taskId) ||
            repo.Head.CanonicalName != $"refs/heads/factory/{taskId:N}")
            return 2;
        var branch = repo.Head.CanonicalName;
        repo.Network.Push(remote, $"{branch}:{branch}");
        if (draft && !File.Exists("skip-draft"))
            FixturePullRequests.OpenOrUpdate(worktree.Parent.FullName, path, branch, repo.Head.Tip.Sha, expectedDraft);
    }
}

Console.Error.WriteLine("Synthetic diagnostic");
// Report the process environment independently of the controller's request file.
Console.WriteLine(JsonSerializer.Serialize(new { type = "system", subtype = "init", route }));
Console.Write("""{"type":"assistant","text":"part""");
Console.Out.Flush();
if (File.Exists("hold"))
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    while (!File.Exists("next") && !File.Exists("release"))
    {
        if (timeout.IsCancellationRequested)
            return 3;
        await Task.Delay(50);
    }
}
Console.WriteLine("""ial"}""");
if (File.Exists("hold"))
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    while (!File.Exists("release"))
    {
        if (timeout.IsCancellationRequested)
            return 3;
        await Task.Delay(50);
    }
}
if (candidate)
{
    if (!push)
        WriteCandidate(attemptId, feedback);
    if (!File.Exists("report-success"))
        return 4; // Interrupted fixtures exit after writing, without emitting a result.
}
Console.Write("""{"type":"result","subtype":"success","is_error":false}""");
if (!File.Exists("torn"))
    Console.WriteLine();
return File.Exists("fail") ? 1 : 0;

static void WriteCandidate(Guid attemptId, string? feedback)
{
    using var repo = new Repository(Environment.CurrentDirectory);
    var sha = repo.Head.Tip.Sha;
    var fixOutput = feedback == $"{sha}. Output mismatch. Print exactly ready without a trailing newline.";
    var fixBuild = feedback == $"{sha}. Compilation failed. Check that Program.cs and Message.cs build together.";
    if (feedback != null && !fixOutput && !fixBuild)
        throw new InvalidOperationException("Unexpected repair request or changed checkout.");

    File.WriteAllText("Program.cs", File.Exists("wrong-output") && !fixOutput
        ? "System.Console.WriteLine(Message.Text);" : "System.Console.Write(Message.Text);");
    File.WriteAllText("Message.cs", "static class Message { public const string Text = \"ready\"; }");
    if (!File.Exists("edits-only"))
    {
        if (File.Exists("missing-source") && !fixBuild)
            Commands.Stage(repo, "Program.cs");
        else
            Commands.Stage(repo, new[] { "Program.cs", "Message.cs" });
        var author = new Signature("Fixture", "fixture@example.invalid", DateTimeOffset.UtcNow);
        var marker = File.Exists("unrelated") ? Guid.NewGuid() : attemptId;
        repo.Commit($"Synthetic change\n\nFactory-Attempt: {marker:N}", author, author);
    }
}
