using System.Diagnostics;
using Factory.Tests;
using Npgsql;
using Xunit;

namespace Factory.WorkflowTests;

public class MigrationOnStartTests : PostgresScenario
{
    private const string AppliedMigrations = "database migrations";

    [PostgresFact]
    public async Task A_command_creates_a_missing_database_and_migrates_it_once()
    {
        var missing = Database($"fresh_{Guid.NewGuid():N}");

        var first = await CommandAsync(missing);
        var second = await CommandAsync(missing);

        // No run has this ID, so the command refuses, after asking the new tables.
        Assert.Equal(2, first.ExitCode);
        Assert.Contains(AppliedMigrations, first.Error);
        Assert.Contains("No run with this ID", first.Error);
        Assert.Equal(2, second.ExitCode);
        Assert.DoesNotContain(AppliedMigrations, second.Error);
    }

    [PostgresFact]
    public async Task The_server_creates_a_missing_database_as_it_starts()
    {
        var missing = Database($"fresh_{Guid.NewGuid():N}");
        using var server = Start(missing, "--urls=http://127.0.0.1:0");
        var output = server.StandardOutput.ReadToEndAsync();
        var error = server.StandardError.ReadLineAsync();
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(1));
            Assert.Contains(AppliedMigrations, await error.WaitAsync(limit.Token));
        }
        finally
        {
            server.Kill();
            await server.WaitForExitAsync();
        }
    }

    [PostgresFact]
    public async Task A_command_reports_a_database_it_cannot_reach()
    {
        var unreachable = new NpgsqlConnectionStringBuilder(ConnectionString) { Port = 1, Timeout = 3 };

        var result = await CommandAsync(unreachable.ConnectionString);

        Assert.Equal(2, result.ExitCode);
        Assert.StartsWith("Cannot prepare the factory's database.", result.Error);
    }

    private string Database(string name)
        => new NpgsqlConnectionStringBuilder(ConnectionString) { Database = name }.ConnectionString;

    private static Process Start(string connectionString, params string[] arguments)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.ArgumentList.Add(typeof(Factory.Api.FactoryHost).Assembly.Location);
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        start.Environment["ConnectionStrings__Factory"] = connectionString;
        return Process.Start(start)!;
    }

    private static async Task<(int ExitCode, string Error)> CommandAsync(string connectionString)
    {
        using var process = Start(connectionString, "stop", Guid.NewGuid().ToString());
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        await process.WaitForExitAsync(limit.Token);
        await output;
        return (process.ExitCode, await error);
    }
}
