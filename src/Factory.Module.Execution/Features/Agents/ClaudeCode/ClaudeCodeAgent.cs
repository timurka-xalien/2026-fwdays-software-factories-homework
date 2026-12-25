using System.Text.Json;
using Factory.Infrastructure.Local;
using Factory.Module.Execution.Contracts;

namespace Factory.Module.Execution.Features.Agents.ClaudeCode;

// Claude Code in print mode. https://code.claude.com/docs/en/headless
internal sealed class ClaudeCodeAgent(AgentExecutables executables) : ICodingAgent
{
    public string Name => "claude-code";

    public AgentLaunch Prepare(AgentAssignment assignment)
    {
        var executable = executables.ClaudeCode ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin",
            OperatingSystem.IsWindows() ? "claude.exe" : "claude");
        if (!Path.IsPathFullyQualified(executable) || !File.Exists(executable))
            throw new FileNotFoundException($"Claude Code was not found at '{executable}'.");

        // The task goes to standard input, so its text needs no quoting and may be long.
        List<string> arguments =
        [
            "-p", "Carry out the task given on standard input.",
            "--output-format", "stream-json", "--verbose",
            "--permission-mode", "bypassPermissions",
            // Only the project's settings and no tool servers: the owner's own hooks and servers stay out.
            "--setting-sources", "project", "--strict-mcp-config",
            // The factory chooses the conversation's ID, so a later step can resume it.
            "--session-id", assignment.RunId.ToString("D"),
            "--append-system-prompt", assignment.Instructions
        ];
        if (assignment.Model != null)
            arguments.AddRange(["--model", assignment.Model]);

        var environment = ProjectCommand.ToolEnvironment();
        environment["ENABLE_CLAUDEAI_MCP_SERVERS"] = "false";
        environment["CLAUDE_CODE_DISABLE_AUTO_MEMORY"] = "1";
        environment["CLAUDE_CODE_DISABLE_ARTIFACT"] = "1";
        environment["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"] = "1";
        environment["DISABLE_AUTOUPDATER"] = "1";
        // Claude Code bills an API key whenever it sees one, so it gets one only for that billing.
        if (assignment.Billing == AgentBilling.ApiKey)
            environment["ANTHROPIC_API_KEY"] = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY")
                ?? throw new InvalidOperationException("API billing needs ANTHROPIC_API_KEY in the controller.");

        return new(executable, arguments, environment, assignment.Task);
    }

    public AgentRecord? Read(ReadOnlyMemory<byte> line)
    {
        try
        {
            using var document = JsonDocument.Parse(line);
            var record = document.RootElement;
            if (record.ValueKind != JsonValueKind.Object)
                return null;
            return Text(record, "type") switch
            {
                "system" when Text(record, "subtype") == "init" => new()
                {
                    SessionId = Text(record, "session_id"),
                    Model = Text(record, "model"),
                    Extensions = [.. Names(record, "mcp_servers"), .. Names(record, "plugins")]
                },
                "assistant" => new() { Activity = [.. Activity(record)] },
                "result" => new() { Result = Result(record) },
                // Tool results, retries and record types added by later versions.
                _ => null
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static AgentResult Result(JsonElement record)
    {
        // An API error ends a run with subtype "success", so both members matter.
        var succeeded = Text(record, "subtype") == "success" &&
            record.TryGetProperty("is_error", out var error) && error.ValueKind == JsonValueKind.False;
        var message = Text(record, "result") ?? (record.TryGetProperty("errors", out var errors) &&
            errors.ValueKind == JsonValueKind.Array ? string.Join("; ", errors.EnumerateArray()) : null) ??
            Text(record, "subtype");
        decimal? cost = record.TryGetProperty("total_cost_usd", out var total) &&
            total.ValueKind == JsonValueKind.Number && total.TryGetDecimal(out var value) ? value : null;

        long? input = null, output = null;
        if (record.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
        {
            foreach (var name in new[] { "input_tokens", "cache_creation_input_tokens", "cache_read_input_tokens" })
                if (Number(usage, name) is long tokens)
                    input = (input ?? 0) + tokens;
            output = Number(usage, "output_tokens");
        }
        return new(succeeded, message, cost, input, output, (int?)Number(record, "num_turns"));
    }

    private static IEnumerable<string> Activity(JsonElement record)
    {
        if (!record.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object ||
            !message.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
            yield break;
        foreach (var block in content.EnumerateArray().Where(b => b.ValueKind == JsonValueKind.Object))
        {
            var line = Text(block, "type") switch
            {
                "text" => Text(block, "text"),
                "tool_use" => $"{Text(block, "name")} {Target(block)}",
                _ => null
            };
            if (string.IsNullOrWhiteSpace(line))
                continue;
            line = line.ReplaceLineEndings(" ");
            yield return line.Length > 160 ? line[..160] + "..." : line;
        }

        static string? Target(JsonElement block) =>
            block.TryGetProperty("input", out var input) && input.ValueKind == JsonValueKind.Object
                ? Text(input, "file_path") ?? Text(input, "command") ?? Text(input, "pattern") : null;
    }

    private static string? Text(JsonElement record, string name) =>
        record.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    private static long? Number(JsonElement record, string name) =>
        record.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt64(out var number) ? number : null;

    private static IEnumerable<string> Names(JsonElement record, string name) =>
        record.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object)
                .Select(e => Text(e, "name")).OfType<string>().ToArray()
            : [];
}
