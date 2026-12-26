using System.Text.Json;
using System.Text.Json.Serialization;
using Factory.Module.Projects.Contracts;

namespace Factory.Api;

// How a person describes a project, in a file for `project add` or in the body of POST /projects.
// Without checks the project is registered but not set up: a setup task drafts them.
internal sealed record ProjectSettingsFile(string Name, string Repository, string Base,
    IReadOnlyList<string>? Checks = null, string? Setup = null, int CommandTimeoutMinutes = 30, int AttemptLimit = 3,
    string Agent = "claude-code", string? Model = null, int AgentTimeLimitMinutes = 30)
{
    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        // A misspelled key must not silently drop a check.
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public ProjectSettings ToSettings() => new(AttemptLimit,
        Verification: VerificationProfile.ProjectCommandsV1,
        Source: new ProjectSource(Repository, Base, Setup, Checks ?? [], CommandTimeoutMinutes),
        Agent: new AgentSettings(Agent, Model, AgentTimeLimitMinutes));
}
