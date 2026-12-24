using System.Text.Json.Serialization;

namespace Factory.Module.Execution.Contracts;

public interface IClaudePreflight
{
    Task<ClaudePreflightReport> InspectAsync(CancellationToken cancellationToken = default);
}

[JsonConverter(typeof(JsonStringEnumConverter<ClaudeLogin>))]
public enum ClaudeLogin { Unknown, SignedOut, ClaudeAi, ApiKey, Other }

[JsonConverter(typeof(JsonStringEnumConverter<ClaudeFinding>))]
public enum ClaudeFinding
{
    Unavailable, InvalidStatus, Expired, SignedOut, UnsupportedLogin, ConflictingCredentials,
    EnvironmentOverride, ProfileObserved
}

// Diagnostic only. Workflow separately checks the project's billing mode and credential method.
public sealed record ClaudePreflightReport(ClaudeLogin ProfileLogin, ClaudeFinding Finding);
