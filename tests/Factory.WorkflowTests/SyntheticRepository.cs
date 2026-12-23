using Factory.Infrastructure.Local;
using Factory.Module.Execution;
using Factory.Module.Execution.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Factory.Infrastructure.Local.LocalRepository;

namespace Factory.WorkflowTests;

internal sealed class SyntheticRepository : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("factory test-");
    public LocalRepository Repository { get; private set; } = null!;
    public string BaseSha { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await GitAsync(root.FullName, default, "init", "-b", "main", "owner");
        Repository = new LocalRepository(root.FullName);
        Write(Repository.Owner, "note.txt", "original");
        BaseSha = await CommitAsync(Repository.Owner, "note.txt");
    }

    public static void Write(string directory, string file, string text)
        => File.WriteAllText(Path.Combine(directory, file), text);

    public static async Task<string> CommitAsync(string directory, params string[] files)
    {
        await GitAsync(directory, default, ["add", "--", .. files]);
        await GitAsync(directory, default, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
            "commit", "-m", "Synthetic change");
        return await GitAsync(directory, default, "rev-parse", "HEAD");
    }

    public void Dispose()
    {
        // Git objects can be read-only on Windows. Only remove this fixture's private temporary root.
        if (root.Parent?.FullName != Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) ||
            !root.Name.StartsWith("factory test-", StringComparison.Ordinal))
            throw new InvalidOperationException("Unexpected fixture directory.");
        foreach (var file in root.EnumerateFiles("*", SearchOption.AllDirectories))
            file.IsReadOnly = false;
        root.Delete(recursive: true);
    }
}

public class WorkspaceTests
{
    [Fact]
    public async Task Reopening_preserves_all_edits_and_rejects_an_unexpected_branch()
    {
        using var fixture = new SyntheticRepository();
        await fixture.InitializeAsync();
        var repository = fixture.Repository;
        await using var services = new ServiceCollection().AddExecution(null).BuildServiceProvider();
        var workspace = services.GetRequiredService<IImplementationWorkspace>();
        var taskId = Guid.NewGuid();
        var directory = await workspace.OpenAsync(repository, taskId, fixture.BaseSha);
        SyntheticRepository.Write(directory, "note.txt", "staged");
        await GitAsync(directory, default, "add", "note.txt");
        SyntheticRepository.Write(directory, "note.txt", "unstaged");
        SyntheticRepository.Write(directory, "other.txt", "untracked");

        Assert.Equal(directory, await workspace.OpenAsync(repository, taskId, fixture.BaseSha));
        Assert.Equal("staged", await GitAsync(directory, default, "show", ":note.txt"));
        Assert.Equal("unstaged", File.ReadAllText(Path.Combine(directory, "note.txt")));
        Assert.Equal("untracked", File.ReadAllText(Path.Combine(directory, "other.txt")));
        Assert.Equal("MM note.txt\n?? other.txt", await GitAsync(directory, default, "status", "--porcelain"));
        Assert.Equal("original", File.ReadAllText(Path.Combine(repository.Owner, "note.txt")));
        await GitAsync(directory, default, "switch", "-c", "unexpected");
        await Assert.ThrowsAsync<IOException>(() => workspace.OpenAsync(repository, taskId, fixture.BaseSha));
    }

    [Fact]
    public void A_branch_tag_or_abbreviation_cannot_be_submitted_as_a_commit_id()
    {
        foreach (var value in new[] { "HEAD", "refs/heads/main", "v1", "abc1234", "--force", new string('z', 40) })
            Assert.Throws<ArgumentException>(() => RequireCommitId(value));
    }
}
