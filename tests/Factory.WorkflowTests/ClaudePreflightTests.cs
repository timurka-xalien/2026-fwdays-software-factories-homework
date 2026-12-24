using System.Text;
using System.Text.Json;
using Factory.Module.Execution.Contracts;
using Factory.Module.Execution.Features.Cli;
using Xunit;

namespace Factory.WorkflowTests;

public class ClaudePreflightTests
{
    private const string Account = """
        {"loggedIn":true,"authMethod":"claude.ai","apiProvider":"firstParty","email":"private@example.invalid",
         "subscriptionType":"paid","loginExpiresAt":"2030-01-01T00:00:00Z","extraUsageEnabled":false,
         "paidOverageEnabled":false,"autoReloadEnabled":false,"privateField":"never-return-this"}
        """;
    private const string Key = """{"loggedIn":true,"authMethod":"api_key","apiProvider":"firstParty"}""";
    private static readonly DateTimeOffset Now = new(2029, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Provider_spending_settings_do_not_change_login_or_appear_in_output()
    {
        var report = Read(Account);
        Assert.Equal(ClaudeLogin.ClaudeAi, report.ProfileLogin);
        Assert.Equal(ClaudeFinding.ProfileObserved, report.Finding);
        Assert.Equal("""
            {"ProfileLogin":"ClaudeAi","Finding":"ProfileObserved"}
            """, JsonSerializer.Serialize(report));
        Assert.DoesNotContain("private", report.ToString());
        Assert.Equal(report, Read(Account.Replace("false", "true")));
        Assert.Equal(report, Read(Key.Replace("api_key", "claude.ai")));
        Assert.Equal(ClaudeFinding.ProfileObserved, Read(Key).Finding);
    }

    [Fact]
    public void Overrides_are_never_silently_resolved_by_precedence()
    {
        var api = new ClaudeInputs(true, false, false);
        var oauth = new ClaudeInputs(false, true, false);
        Assert.Equal(ClaudeFinding.ConflictingCredentials, Read(Account, api).Finding);
        Assert.Equal(ClaudeFinding.ConflictingCredentials, Read(Key, oauth).Finding);
        Assert.Equal(ClaudeFinding.EnvironmentOverride, Read(Account, new(false, false, true)).Finding);
        Assert.Equal(ClaudeFinding.EnvironmentOverride, Read(Key, api).Finding);
        Assert.Equal(ClaudeFinding.ConflictingCredentials, Read(LoggedOut, new(true, true, false), 1).Finding);
    }

    private const string LoggedOut = """{"loggedIn":false,"authMethod":"none"}""";

    [Fact]
    public void Login_and_exit_code_must_agree()
    {
        Assert.Equal(ClaudeFinding.SignedOut, Read(LoggedOut, exit: 1).Finding);
        Assert.Equal(ClaudeFinding.InvalidStatus, Read(LoggedOut).Finding);
        Assert.Equal(ClaudeFinding.InvalidStatus, Read(Account, exit: 1).Finding);
        Assert.Equal(ClaudeFinding.InvalidStatus, Read(Account, exit: 2).Finding);
        Assert.Equal(ClaudeFinding.Expired, Read(Account.Replace("2030", "2029")).Finding);
        Assert.Equal(ClaudeFinding.InvalidStatus, Read(Account.Replace("2030", "bad")).Finding);
    }

    [Fact]
    public void Unknown_sources_do_not_establish_a_first_party_login()
    {
        foreach (var method in new[] { "third_party", "api_key_helper", "oauth_token", "unknown" })
            Assert.Equal(ClaudeFinding.UnsupportedLogin, Read(Account.Replace("claude.ai", method)).Finding);
        Assert.Equal(ClaudeFinding.UnsupportedLogin, Read(Key.Replace("firstParty", "other")).Finding);
    }

    [Fact]
    public void Invalid_or_oversized_json_is_discarded_without_echoing_it()
    {
        foreach (var text in new[]
        {
            "private", "[]", "{}", Account[..^1], Account + Account,
            Account.Replace("true", "1"), Account.Replace("true", "true,\"loggedIn\":true"),
            Account.PadRight(ClaudeStatus.MaxBytes + 1)
        })
            Assert.Equal(new ClaudePreflightReport(ClaudeLogin.Unknown, ClaudeFinding.InvalidStatus), Read(text));
    }

    [Fact]
    public void Command_uses_only_the_native_profile_status_and_an_allowlist_of_environment_names()
    {
        var directory = Path.GetTempPath();
        var command = ClaudePreflight.StatusCommand(directory);
        Assert.True(Path.IsPathFullyQualified(command.FileName));
        Assert.Equal(OperatingSystem.IsWindows() ? "claude.exe" : "claude", Path.GetFileName(command.FileName));
        Assert.Equal(directory, command.WorkingDirectory);
        Assert.Equal(new[] { "--setting-sources", "user", "auth", "status", "--json" }, command.ArgumentList);
        Assert.False(command.UseShellExecute);
        Assert.True(command.RedirectStandardInput && command.RedirectStandardError && command.RedirectStandardOutput);
        if (OperatingSystem.IsLinux())
        {
            Assert.Equal(new[] { "CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC", "HOME" },
                command.Environment.Keys.Order(StringComparer.Ordinal));
            return;
        }
        Assert.All(command.Environment.Keys, key => Assert.Contains(key, new[]
        {
            "SystemRoot", "APPDATA", "LOCALAPPDATA", "TEMP", "TMP", "USERPROFILE", "CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"
        }));
    }

    private static ClaudePreflightReport Read(string json, ClaudeInputs inputs = default, int exit = 0)
        => ClaudeStatus.Interpret(exit, Encoding.UTF8.GetBytes(json), inputs, Now);
}
