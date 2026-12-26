using System.Text.Json;
using System.Text.Json.Serialization;
using Factory.Infrastructure.Local;

namespace Factory.Module.Workflow.Features.Tasks;

// What a setup agent proposes, as it commits it. The factory reads only this file from the agent's commit.
// Checks and Failing are the agent's claim. The factory runs both and sorts them itself.
internal sealed record SetupDraft(IReadOnlyList<string> Checks, string? Setup = null,
    IReadOnlyList<FailingCommand>? Failing = null, string? Notes = null)
{
    public const string FileName = "factory-setup.json";
    private const int LargestFile = 64 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        // A misspelled key must not silently drop a check.
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static SetupDraft FromJson(string json) => JsonSerializer.Deserialize<SetupDraft>(json, Json)!;

    // Either the draft or what is wrong with it, in words for the agent.
    public static async Task<(SetupDraft? Draft, string? Problem)> ReadAsync(string repository, string sha,
        CancellationToken token)
    {
        var file = $"{sha}:{FileName}";
        var size = await LocalCommand.RunAsync(repository, "git", token, "cat-file", "-s", file);
        if (size.ExitCode != 0)
            return (null, $"The commit has no {FileName} in the repository root.");
        if (long.Parse(size.Output.Trim()) > LargestFile)
            return (null, $"{FileName} is larger than {LargestFile / 1024} KB.");

        var content = await LocalRepository.GitAsync(repository, token, "cat-file", "blob", file);
        try
        {
            var draft = JsonSerializer.Deserialize<SetupDraft>(content.TrimStart('\uFEFF'), Json);
            if (draft == null)
                return (null, $"{FileName} is empty.");
            var commands = draft.Commands();
            if (draft.Setup != null)
                commands = commands.Append(draft.Setup);
            return commands.All(IsOneLine) ? (draft, null)
                : (null, $"Every command in {FileName} must be one non-empty line.");
        }
        catch (JsonException error)
        {
            return (null, $"{FileName} is not in the requested format. {error.Message}");
        }
    }

    // Every check the draft names, whatever the agent said about it.
    public IEnumerable<string> Commands() => Checks.Concat((Failing ?? []).Select(f => f.Command));

    private static bool IsOneLine(string? command)
        => !string.IsNullOrWhiteSpace(command) && command.AsSpan().IndexOfAny('\r', '\n') < 0;
}

// A check the project declares that fails today.
internal sealed record FailingCommand(string Command, string Reason);
