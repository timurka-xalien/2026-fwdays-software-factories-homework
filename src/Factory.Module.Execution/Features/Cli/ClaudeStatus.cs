using System.Text.Json;
using Factory.Module.Execution.Contracts;

namespace Factory.Module.Execution.Features.Cli;

internal readonly record struct ClaudeInputs(bool ApiKey, bool OAuthToken, bool OtherOverride)
{
    internal static ClaudeInputs Current()
    {
        static bool Set(string name) => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name));

        return new(Set("ANTHROPIC_API_KEY"), Set("CLAUDE_CODE_OAUTH_TOKEN"),
            Set("ANTHROPIC_AUTH_TOKEN") || Set("ANTHROPIC_BASE_URL") || Set("CLAUDE_CONFIG_DIR") ||
            Set("CLAUDE_CODE_USE_BEDROCK") || Set("CLAUDE_CODE_USE_VERTEX") || Set("CLAUDE_CODE_USE_FOUNDRY"));
    }
}

internal static class ClaudeStatus
{
    internal const int MaxBytes = 64 * 1024;

    internal static ClaudePreflightReport Interpret(int exitCode, ReadOnlyMemory<byte> output,
        ClaudeInputs inputs, DateTimeOffset now)
    {
        var invalid = new ClaudePreflightReport(ClaudeLogin.Unknown, ClaudeFinding.InvalidStatus);
        if (output.Length > MaxBytes || exitCode is not (0 or 1))
            return invalid;

        try
        {
            using var json = JsonDocument.Parse(output, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("loggedIn", out var loggedIn) ||
                !root.TryGetProperty("authMethod", out var method) || method.ValueKind != JsonValueKind.String)
                return invalid;

            if (exitCode == 1 && loggedIn.ValueKind == JsonValueKind.False && method.ValueEquals("none"u8))
                return Assess(ClaudeLogin.SignedOut, inputs);

            if (exitCode != 0 || loggedIn.ValueKind != JsonValueKind.True || method.ValueEquals("none"u8) ||
                !root.TryGetProperty("apiProvider", out var provider) || provider.ValueKind != JsonValueKind.String)
                return invalid;

            if (root.TryGetProperty("loginExpiresAt", out var expiry) && expiry.ValueKind != JsonValueKind.Null)
            {
                if (expiry.ValueKind != JsonValueKind.String || !expiry.TryGetDateTimeOffset(out var end))
                    return invalid;
                if (end <= now)
                    return new(ClaudeLogin.Unknown, ClaudeFinding.Expired);
            }

            var login = ClaudeLogin.Other;
            if (provider.ValueEquals("firstParty"u8))
            {
                if (method.ValueEquals("claude.ai"u8))
                    login = ClaudeLogin.ClaudeAi;
                else if (method.ValueEquals("api_key"u8))
                    login = ClaudeLogin.ApiKey;
            }
            return Assess(login, inputs);
        }
        catch (JsonException)
        {
            return invalid;
        }
    }

    private static ClaudePreflightReport Assess(ClaudeLogin profile, ClaudeInputs inputs)
    {
        // The child didn't inherit credential variables. A saved login can coexist with an environment key.
        var key = inputs.ApiKey || profile == ClaudeLogin.ApiKey;
        var oauth = inputs.OAuthToken || profile == ClaudeLogin.ClaudeAi;
        if (key && oauth)
            return new(profile, ClaudeFinding.ConflictingCredentials);
        if (inputs.OtherOverride || inputs.ApiKey || inputs.OAuthToken)
            return new(profile, ClaudeFinding.EnvironmentOverride);

        return new(profile, profile switch
        {
            ClaudeLogin.SignedOut => ClaudeFinding.SignedOut,
            ClaudeLogin.ClaudeAi or ClaudeLogin.ApiKey => ClaudeFinding.ProfileObserved,
            _ => ClaudeFinding.UnsupportedLogin
        });
    }
}
