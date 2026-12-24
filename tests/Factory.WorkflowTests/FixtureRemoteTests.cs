using Factory.Infrastructure.Local;
using Factory.Module.Execution;
using Factory.Module.Execution.Contracts;
using Factory.Module.Execution.Features.Cli;
using Factory.Module.Execution.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Factory.Infrastructure.Local.LocalRepository;

namespace Factory.WorkflowTests;

public class FixtureRemoteTests
{
    internal static async Task<string> AddRemoteAsync(LocalRepository repository)
    {
        var path = Path.Combine(repository.Root, "remote.git").Replace(Path.DirectorySeparatorChar, '/');
        await GitAsync(repository.Root, default, "init", "--bare", "-b", "main", path);
        await GitAsync(repository.Owner, default, "remote", "add", "fixture", path);
        return path;
    }

    [Fact]
    public async Task Push_fixture_updates_only_the_assigned_branch_and_rejects_another_push_destination()
    {
        using var fixture = new SyntheticRepository();
        await fixture.InitializeAsync();
        var repository = fixture.Repository;
        var path = await AddRemoteAsync(repository);
        await using var services = new ServiceCollection().AddExecution(null).BuildServiceProvider();
        var workspace = services.GetRequiredService<IImplementationWorkspace>();
        var taskId = Guid.NewGuid();
        var directory = await workspace.OpenAsync(repository, taskId, fixture.BaseSha);
        Assert.Null(await FixtureRemote.ReadAsync(repository, taskId, default));
        var run = new CliRun { AttemptId = Guid.NewGuid(), RepositoryRoot = repository.Root,
            StartingSha = fixture.BaseSha, Deadline = DateTimeOffset.UtcNow.AddMinutes(1),
            Recovery = Reconciliation.Pending, Publication = PublicationState.Pending };
        using var cli = ClaudeAdapter.Launch(directory, run, MockBillingRoute.Subscription);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (cli.ExitCode() == null)
            await Task.Delay(50, limit.Token);
        Assert.True(cli.ExitCode() == 4, File.ReadAllText(Path.Combine(run.DirectoryPath, "stderr")));
        var head = await workspace.ReadHeadAsync(repository, taskId, default);
        Assert.NotEqual(fixture.BaseSha, head);
        Assert.Equal(head, await FixtureRemote.ReadAsync(repository, taskId, default));
        Assert.Equal($"refs/heads/factory/{taskId:N}", await GitAsync(path, default, "for-each-ref", "--format=%(refname)"));

        await GitAsync(directory, default, "remote", "set-url", "--push", "fixture", path + ".other");
        await Assert.ThrowsAsync<IOException>(() => FixtureRemote.ReadAsync(repository, taskId, default));
    }
}
