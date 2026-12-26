using System.Diagnostics;
using System.Text;
using System.Text.Json;

// Behaves like Claude Code in print mode, without a model. The task on standard input is a script with one
// step per line, and each step is reported as a tool call, its result included. A step starting with "first:"
// runs only on a task's first attempt, one starting with "retry:" only when the factory tells of an earlier one.
// A setup task's assignment starts with the factory's own brief, so its script is the owner's notes.
internal static class ScriptedAgent
{
    public static async Task<int> RunAsync(string[] args)
    {
        // For assertions on how it was launched. Values of secrets are never written.
        await Console.Error.WriteLineAsync("args " + JsonSerializer.Serialize(args));
        await Console.Error.WriteLineAsync("environment " + JsonSerializer.Serialize(
            Environment.GetEnvironmentVariables().Keys.Cast<string>().Order()));

        var session = Value(args, "--session-id");
        Emit(new
        {
            type = "system", subtype = "init", session_id = session, model = Value(args, "--model"),
            mcp_servers = Array.Empty<object>(), plugins = Array.Empty<object>()
        });

        // Claude Code reads UTF-8, whatever the console's code page is.
        using var input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
        var assignment = await input.ReadToEndAsync();
        // What the factory appends for a later attempt is not part of the script.
        var sections = assignment.Split("## Earlier attempts", 2);
        var retry = sections.Length > 1;
        await Console.Error.WriteLineAsync("assignment " + JsonSerializer.Serialize(assignment));

        // A recorded response belongs to the test harness, outside both agents' clones and prompts.
        var replay = Path.GetFullPath("../../../replay");
        if (assignment.StartsWith("Draft private acceptance tests", StringComparison.Ordinal))
        {
            var reply = await File.ReadAllTextAsync(Path.Combine(replay, "draft.json"));
            Emit(Result(session, "success", false, reply, 1));
            return 0;
        }
        var answer = Path.Combine(replay, "answer");
        if (Directory.Exists(answer) && File.Exists(Path.Combine(replay, "draft.json")))
        {
            foreach (var path in Directory.EnumerateFiles(answer, "*", SearchOption.AllDirectories))
            {
                var target = Path.GetRelativePath(answer, path);
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(target))!);
                File.Copy(path, target, overwrite: true);
            }
            Git("add", "--all");
            Git("commit", "--quiet", "--message", "Replay recorded answer");
            Emit(Result(session, "success", false, "Replayed.", 1));
            return 0;
        }

        var script = sections[0].Split("## Notes from the owner") is [_, var notes] ? notes : sections[0];

        var turns = 0;
        foreach (var written in script.Split('\n'))
        {
            var line = written.Trim();
            if (line.StartsWith(retry ? "retry:" : "first:", StringComparison.Ordinal))
                line = line[6..];
            else if (line.StartsWith("first:", StringComparison.Ordinal) || line.StartsWith("retry:", StringComparison.Ordinal))
                continue;
            if (string.IsNullOrWhiteSpace(line))
                continue;
            var parts = line.Trim().Split(' ', 2);
            var (step, value) = (parts[0], parts.Length > 1 ? parts[1] : "");
            turns++;
            Emit(new
            {
                type = "assistant",
                message = new { content = new[] { new { type = "tool_use", name = step, input = new { command = value } } } }
            });
            switch (step)
            {
                case "write":
                    var file = value.Split(' ', 2);
                    await File.AppendAllTextAsync(file[0], (file.Length > 1 ? file[1] : "") + "\n");
                    break;
                case "requirement":
                    break; // Public text that accompanies a scripted coding assignment.
                case "commit":
                    Git("add", "--all");
                    Git("commit", "--quiet", "--message", value);
                    break;
                case "stash":
                    Git("stash", "push", "--quiet", "--include-untracked");
                    break;
                case "git":
                    Git(value.Split(' '));
                    break;
                case "wait":
                    await Task.Delay(int.Parse(value));
                    break;
                case "spawn":
                    // A program that outlives this step, like a dev server a real agent starts.
                    var start = new ProcessStartInfo(Environment.ProcessPath!, ["--sleep", "60000"]);
                    if (value == "detached" && OperatingSystem.IsLinux())
                        start = new("setsid", [Environment.ProcessPath!, "--sleep", "60000"]);
                    start.UseShellExecute = false;
                    using (var child = Process.Start(start)!)
                        await Console.Error.WriteLineAsync($"child {child.Id}");
                    break;
                case "large":
                    Emit(new { type = "user", message = new { content = new string('x', int.Parse(value)) } });
                    break;
                case "crash":
                    return 3;
                case "fail":
                    Emit(Result(session, "success", true, "API Error: scripted", turns));
                    return 1;
                default:
                    throw new InvalidOperationException($"Unknown step '{step}'.");
            }
            Emit(new { type = "user", message = new { content = new[] { new { type = "tool_result", content = "ok" } } } });
        }
        Emit(Result(session, "success", false, "Done.", turns));
        return 0;
    }

    private static object Result(string? session, string subtype, bool error, string result, int turns) => new
    {
        type = "result", subtype, is_error = error, result, session_id = session, num_turns = turns,
        total_cost_usd = 0.0123m,
        usage = new { input_tokens = 10, cache_creation_input_tokens = 20, cache_read_input_tokens = 30, output_tokens = 40 }
    };

    private static void Emit(object record)
    {
        Console.WriteLine(JsonSerializer.Serialize(record));
        Console.Out.Flush();
    }

    private static string? Value(string[] args, string name)
    {
        var index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    private static void Git(params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo("git", arguments) { UseShellExecute = false })!;
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"git {arguments[0]} failed.");
    }
}
