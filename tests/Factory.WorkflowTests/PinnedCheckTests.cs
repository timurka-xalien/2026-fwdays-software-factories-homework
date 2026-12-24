using Factory.Module.Projects.Contracts;
using Factory.Module.Verification.Contracts;
using Factory.Module.Workflow;
using Factory.Module.Workflow.Contracts;
using Factory.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Factory.WorkflowTests.SyntheticRepository;

namespace Factory.WorkflowTests;

public partial class CliRehearsalTests
{
    [PostgresFact]
    public async Task Pinned_check_for_recovered_writer_survives_a_project_edit_before_the_first_report()
    {
        var sha = await CompleteWriterAsync();
        var pending = await DeliverAsync();
        Assert.Equal(WorkflowStatus.AwaitingVerification, pending.Status);
        Assert.Equal(sha, pending.CandidateSha);
        Assert.Equal("synthetic-output/v1", pending.RequirementsVersion);
        Assert.Equal("two-file-dotnet/v1", pending.CheckerVersion);

        await using var restarted = CandidateReviewTests.OpenServices(ConnectionString, new Kbd01Responses());
        await using var scope = restarted.CreateAsyncScope();
        var verifier = scope.ServiceProvider.GetRequiredService<ICandidateVerifier>();
        var projects = scope.ServiceProvider.GetRequiredService<IProjectRegistry>();
        var original = (await projects.GetCurrentAsync(pending.ProjectId))!;
        await projects.UpdateSettingsAsync(original.ProjectId, original.VersionId,
            original.Settings with { Verification = VerificationProfile.Kbd01PublicV1 });
        Assert.Null(await verifier.FindAsync(attemptId));
        var review = scope.ServiceProvider.GetRequiredService<ICandidateReview>();
        await review.CheckRecoveredAsync();
        await review.CheckRecoveredAsync();
        var report = await verifier.FindAsync(attemptId);
        Assert.Equal(sha, report!.CandidateSha);
        Assert.Equal(original.VersionId, report.ConfigurationVersionId);
        Assert.Equal(pending.CheckerVersion, report.CheckerVersion);
        Assert.Equal(pending.RequirementsVersion, report.RequirementsVersion);
        Assert.Equal(Verdict.Passed, report.Verdict);
        Assert.Equal(WorkflowStatus.Verified, (await DeliverAsync()).Status);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM execution.attempts"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM infrastructure.event_log WHERE event_type = 'CandidateChecked'"));
    }
}

public partial class CandidateReviewTests
{
    [PostgresFact]
    public async Task Pinned_check_must_match_both_versions_before_a_report_can_change_workflow()
    {
        using var fixture = new SyntheticRepository();
        await fixture.InitializeAsync();
        await using var provider = OpenServices(ConnectionString, new Kbd01Responses());
        await using var scope = provider.CreateAsyncScope();
        var run = new Run(scope.ServiceProvider);
        var task = await run.StartAsync(VerificationProfile.Kbd01PublicV1);
        var repo = fixture.Repository;
        var directory = await run.Workspace.OpenAsync(repo, task.TaskId, fixture.BaseSha);
        await CommitAnswersAsync(directory, wholeLine: true);
        await run.Review.CaptureAsync(repo, task.TaskId, task.LastAttemptId!.Value);
        await run.Review.CheckAsync(repo, task.TaskId);

        // The report and event agree with each other, but the captured input no longer matches.
        foreach (var column in new[] { "requirements_version", "checker_version" })
        {
            await ExecuteAsync($"UPDATE workflow.continuations SET {column} = 'other/v2'");
            await run.DeliverAsync();
            Assert.Equal(WorkflowStatus.AwaitingVerification, (await run.Workflow.GetAsync(task.TaskId))!.Status);
            Assert.Equal(1, await CountAsync("SELECT count(*) FROM workflow.continuations"));
            Assert.Equal(1, await CountAsync("""
                SELECT count(*) FROM infrastructure.outbox WHERE event_type = 'CandidateChecked' AND dispatched_at IS NULL
                """));
            await ExecuteAsync("""
                UPDATE workflow.continuations SET requirements_version = 'kbd-01-public/v1', checker_version = 'kbd-01-utf8/v1'
                """);
        }
        await run.DeliverAsync();
        Assert.Equal(WorkflowStatus.Ready, (await run.Workflow.GetAsync(task.TaskId))!.Status);
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM workflow.continuations"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM verification.reports"));
    }

    [PostgresFact]
    public async Task Pinned_check_upgrade_keeps_legacy_candidates_without_guessing_their_versions()
    {
        var services = new ServiceCollection().AddWorkflow(ConnectionString);
        var context = Assert.Single(services.Select(s => s.ServiceType), t => t.Name == "WorkflowDbContext");
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var db = (DbContext)scope.ServiceProvider.GetRequiredService(context);
        await db.Database.MigrateAsync("ProviderAuthorization");
        var task = Guid.NewGuid();
        var sha = new string('b', 40);
        await ExecuteAsync($"""
            INSERT INTO workflow.tasks (id, project_id, start_version_id, status) VALUES
              ('{task}', gen_random_uuid(), gen_random_uuid(), 'AwaitingVerification'),
              (gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), 'Verified');
            INSERT INTO workflow.continuations
              (request_id, task_id, number, subscription, attempt_id, candidate_sha, verification_version_id)
            VALUES (gen_random_uuid(), '{task}', 1, 'Primary', gen_random_uuid(), '{sha}', gen_random_uuid());
            """);
        await db.Database.MigrateAsync();
        Assert.Equal(1, await CountAsync($"""
            SELECT count(*) FROM workflow.tasks t JOIN workflow.continuations c ON t.id = c.task_id
            WHERE t.id = '{task}' AND t.status = 'NeedsReview' AND c.candidate_sha = '{sha}'
              AND c.requirements_version IS NULL AND c.checker_version IS NULL
            """));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM workflow.tasks WHERE status = 'Verified'"));
    }
}
