using System.Text.Json;
using System.Text.Json.Serialization;
using Factory.Infrastructure.Persistence;
using Factory.Module.Projects;
using Factory.Module.Projects.Contracts;
using Factory.Module.Verification;
using Factory.Module.Verification.Contracts;

namespace Factory.Api;

// The way to use project checks until the HTTP API exists. Neither command starts the web server or a worker.
internal static class ProjectCli
{
    private const string Usage = """
        project add <settings.json>
        check <projectId> [branch or commit, default: the project's base]
        """;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        // A misspelled key must not silently drop a check.
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private sealed record SettingsFile(string Name, string Repository, string Base, IReadOnlyList<string> Checks,
        string? Setup = null, int CommandTimeoutMinutes = 30, int AttemptLimit = 3,
        string Agent = "claude-code", string? Model = null, int AgentTimeLimitMinutes = 30);

    // 0 passed or registered, 1 failed, 2 the request was wrong, 3 no verdict.
    public static async Task<int> RunAsync(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(FactoryConfiguration.HostSettings());
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        var connectionString = builder.Configuration.GetConnectionString("Factory");
        if (string.IsNullOrWhiteSpace(connectionString))
            return Refuse("Set ConnectionStrings__Factory to the factory's database.");
        if (!await FactoryDatabase.PrepareAsync(connectionString))
            return 2;
        builder.Services.AddInfrastructure(connectionString).AddProjects(connectionString)
            .AddVerification(connectionString);
        using var host = builder.Build();
        await using var scope = host.Services.CreateAsyncScope();
        var projects = scope.ServiceProvider.GetRequiredService<IProjectRegistry>();
        try
        {
            if (args is ["project", "add", var file])
                return await AddAsync(projects, file);
            if (args is ["check", var id, .. var rest] && rest.Length <= 1 && Guid.TryParse(id, out var projectId))
            {
                var data = FactoryConfiguration.DataDirectory(builder.Configuration);
                return await CheckAsync(projects, scope.ServiceProvider.GetRequiredService<ICommitCheck>(),
                    projectId, rest.SingleOrDefault(), data);
            }
            return Refuse(Usage);
        }
        catch (Exception error) when (error is ArgumentException or JsonException or IOException or UnauthorizedAccessException)
        {
            return Refuse(error.Message);
        }
    }

    private static async Task<int> AddAsync(IProjectRegistry projects, string file)
    {
        var settings = JsonSerializer.Deserialize<SettingsFile>(await File.ReadAllTextAsync(file), Json)
            ?? throw new ArgumentException("The settings file is empty.");
        var source = new ProjectSource(settings.Repository, settings.Base, settings.Setup, settings.Checks,
            settings.CommandTimeoutMinutes);
        var project = await projects.RegisterAsync(settings.Name, new ProjectSettings(settings.AttemptLimit,
            Verification: VerificationProfile.ProjectCommandsV1, Source: source,
            Agent: new AgentSettings(settings.Agent, settings.Model, settings.AgentTimeLimitMinutes)));
        Console.WriteLine(JsonSerializer.Serialize(new { project.ProjectId, project.VersionId }, Json));
        return 0;
    }

    private static async Task<int> CheckAsync(IProjectRegistry projects, ICommitCheck check, Guid projectId,
        string? revision, string data)
    {
        var project = await projects.GetCurrentAsync(projectId);
        if (project?.Settings.Source is not { } source)
            return Refuse("No active project with commands has this ID.");

        var report = await check.CheckAsync(new CommitCheckRequest(projectId, project.VersionId, source.Repository,
            revision ?? source.Base, new CheckCommands(source.Setup, source.Checks,
                TimeSpan.FromMinutes(source.CommandTimeoutMinutes)), data));
        var result = report.Result;
        // The full output is in the evidence file. Show the command that ended the check.
        var stopped = result.Verdict == Verdict.Passed ? null : result.Steps?.LastOrDefault();
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            report.CommitSha,
            settingsVersion = project.VersionId,
            result.Verdict,
            result.Reason,
            commands = result.Steps?.Select(step => new { step.Command, step.ExitCode }),
            result.ModifiedFiles,
            report.EvidencePath,
            report.EvidenceSha256
        }, Json));
        if (stopped != null)
            Console.Error.WriteLine(stopped.Output);
        return result.Verdict switch { Verdict.Passed => 0, Verdict.Failed => 1, _ => 3 };
    }

    private static int Refuse(string message)
    {
        Console.Error.WriteLine(message);
        return 2;
    }
}
