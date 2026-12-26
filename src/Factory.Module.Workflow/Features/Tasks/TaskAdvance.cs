using Factory.Infrastructure.Persistence;
using Factory.Module.Execution.Contracts;
using Factory.Module.Projects.Contracts;
using Factory.Module.Verification.Contracts;
using Factory.Module.Workflow.Contracts;
using Factory.Module.Workflow.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Factory.Module.Workflow.Features.Tasks;

// Does what a task needs next: the first check of the project, an agent's run or the check of its commit.
// Slow work runs outside any transaction. Each step first looks for what already happened, so it can be repeated.
internal sealed class TaskAdvance(WorkflowDbContext db, IProjectRegistry projects, ICommitCheck commits,
    IAgentRuns runs, ICandidateVerifier verifier, ILogger<TaskAdvance> logger)
{
    public async Task AdvancePendingAsync(CancellationToken token)
    {
        var active = await db.FactoryTasks.AsNoTracking()
            .Where(t => t.State == TaskState.Active && t.Stage != TaskStage.Done)
            .OrderBy(t => t.CreatedAt).Select(t => new { t.Id, t.Stage }).ToListAsync(token);
        // One task at a time: a new one starts only when no other is being worked on.
        var started = active.Where(t => t.Stage != TaskStage.ToDo).ToList();
        foreach (var task in started.Count > 0 ? started : active.Take(1).ToList())
        {
            try
            {
                await AdvanceAsync(task.Id, token);
            }
            catch (Exception error) when (!token.IsCancellationRequested)
            {
                logger.LogError("Task {TaskId} could not move on ({ErrorType}). Will retry.", task.Id,
                    error.GetType().Name);
            }
            finally
            {
                db.ChangeTracker.Clear();
            }
        }
    }

    private async Task AdvanceAsync(Guid taskId, CancellationToken token)
    {
        await using var claim = await PostgresSessionLock.TryAcquireAsync(db, $"factory.task.{taskId:N}", token);
        if (claim == null)
            return;
        var task = await db.FactoryTasks.AsNoTracking().Include(t => t.Attempts).AsSplitQuery()
            .SingleAsync(t => t.Id == taskId, token);
        if (task.State != TaskState.Active)
            return;

        switch (task.Stage)
        {
            case TaskStage.ToDo:
                await CheckProjectAsync(task, token);
                break;
            case TaskStage.InProgress:
                await StartAttemptAsync(task, token);
                break;
            case TaskStage.Checks when task.Kind == TaskKind.Setup:
                await CheckDraftAsync(task, token);
                break;
            case TaskStage.Checks when task.Kind == TaskKind.Holdout:
                await ReviewHoldoutAsync(task, token);
                break;
            case TaskStage.Checks:
                await CheckCommitAsync(task, token);
                break;
        }
    }

    // Checks that fail before any work mean the project or its settings are wrong. No agent is paid to find out.
    private async Task CheckProjectAsync(FactoryTask task, CancellationToken token)
    {
        var current = await projects.GetCurrentAsync(task.ProjectId, token);
        if (current?.Settings.Source is not { } source || task.Kind == TaskKind.Code && source.Checks.Count == 0)
        {
            await AskAsync(task.Id, TaskStage.ToDo, TaskQuestionKind.Project, TaskMessages.NoProject, token);
            return;
        }

        // Drafting needs only a readable base. The coding task runs the project's baseline before implementation.
        var drafting = task.Kind != TaskKind.Code;
        var commands = drafting ? new CheckCommands(null, ["exit 0"], Timeout(source)) : Commands(source);
        var report = await commits.CheckAsync(new CommitCheckRequest(task.ProjectId, current.VersionId,
            source.Repository, source.Base, commands, task.DataDirectory), token);
        await ChangeAsync(task.Id, TaskStage.ToDo, locked =>
        {
            locked.BaselineEvidence = report.EvidencePath;
            if (report.Result.Verdict == Verdict.Passed)
            {
                locked.BaseSha = report.CommitSha!;
                locked.NextAttempt(locked.BaseSha, null);
            }
            else
                locked.Ask(TaskQuestionKind.Baseline,
                    drafting ? SetupMessages.NoBase(report) : TaskMessages.BaselineFailed(report));
        }, token);
    }

    private async Task StartAttemptAsync(FactoryTask task, CancellationToken token)
    {
        var attempt = task.LatestAttempt!;
        // An existing run is running, or its end is on its way as an event.
        if (attempt.RunState != null || await runs.GetAsync(attempt.Id, token) != null)
            return;

        // Current settings at every launch.
        var current = await projects.GetCurrentAsync(task.ProjectId, token);
        if (current?.Settings.Source is not { } source || task.Kind == TaskKind.Code && source.Checks.Count == 0)
        {
            await AskAsync(task.Id, TaskStage.InProgress, TaskQuestionKind.Project, TaskMessages.NoProject, token);
            return;
        }
        if (attempt.Number > current.Settings.AttemptLimit + task.GrantedAttempts)
        {
            await AskAsync(task.Id, TaskStage.InProgress, TaskQuestionKind.AttemptLimit,
                TaskMessages.LimitReached(attempt.Number - 1), token);
            return;
        }

        if (!await ChangeAsync(task.Id, TaskStage.InProgress,
                locked => locked.LatestAttempt!.ConfigurationVersionId = current.VersionId, token))
            return;

        var agent = current.Settings.Agent ?? new AgentSettings();
        var previous = task.Attempts.SingleOrDefault(a => a.Number == attempt.Number - 1);
        var brief = task.Kind switch
        {
            TaskKind.Setup => SetupMessages.Brief(task),
            TaskKind.Holdout => TaskMessages.HoldoutBrief(task.Text),
            _ => task.Text
        };
        var assignment = TaskMessages.Assignment(brief, attempt, previous, task.Kind == TaskKind.Holdout);
        try
        {
            await runs.StartAsync(new AgentRunRequest(attempt.Id, task.ProjectId, current.VersionId, agent.Name,
                agent.Model,
                current.Settings.Billing == BillingMode.Api ? AgentBilling.ApiKey : AgentBilling.Subscription,
                TimeSpan.FromMinutes(agent.TimeLimitMinutes), source.Repository, task.BaseSha!,
                task.Kind == TaskKind.Code ? source.Setup : null, Timeout(source), assignment,
                task.DataDirectory, task.Id, attempt.SinceSha, ReplyOnly: task.Kind == TaskKind.Holdout), token);
        }
        catch (ArgumentException error)
        {
            await AskAsync(task.Id, TaskStage.InProgress, TaskQuestionKind.Run,
                $"The agent could not be started. {error.Message} Retry, or stop the task?", token);
            return;
        }

        // A cancel that arrived before the run was recorded found nothing to stop.
        if (await db.FactoryTasks.AnyAsync(t => t.Id == task.Id && t.State == TaskState.Cancelled, token))
            await runs.RequestStopAsync(attempt.Id, token);
    }

    private async Task CheckCommitAsync(FactoryTask task, CancellationToken token)
    {
        var attempt = task.LatestAttempt!;
        if (await verifier.FindAsync(attempt.CheckId, token) != null)
            return; // The verdict is on its way as an event.

        // The commands of the version recorded with the commit. A later edit does not change how it is judged.
        var pinned = await projects.GetVersionAsync(task.ProjectId, attempt.VerificationVersionId!.Value, token);
        var source = pinned?.Settings.Source
            ?? throw new InvalidOperationException("The recorded settings have no project commands.");
        var run = await runs.GetAsync(attempt.Id, token)
            ?? throw new InvalidOperationException("The attempt has no run.");
        await verifier.VerifyCommitAsync(run.CandidateRepository, task.DataDirectory,
            new VerificationRequest(task.ProjectId, task.Id, attempt.CheckId, attempt.VerificationVersionId.Value,
                attempt.CommitSha!, new(attempt.RequirementsVersion!, attempt.CheckerVersion!))
            {
                Commands = Commands(source), HoldoutVersion = task.HoldoutVersion
            }, token);
    }

    // Review the actual bytes that would run. Nothing in the draft is executed before approval.
    private async Task ReviewHoldoutAsync(FactoryTask task, CancellationToken token)
    {
        var run = await runs.GetAsync(task.LatestAttempt!.Id, token);
        var suite = HoldoutSuite.Parse(run?.Message ?? "", task.Text);
        var version = suite == null ? null : await suite.SaveAsync(task.DataDirectory, token);
        await ChangeAsync(task.Id, TaskStage.Checks, locked =>
        {
            if (version == null)
            {
                locked.LatestAttempt!.Verdict = Verdict.Failed;
                locked.LatestAttempt.VerdictReason = "DraftUnusable";
                locked.NextAttempt(locked.BaseSha!, "Invalid holdout draft. Follow the JSON format exactly and " +
                    "quote each requirement verbatim from the request.");
                return;
            }
            locked.Draft = version;
            locked.Stage = TaskStage.HumanReview;
            locked.Ask(TaskQuestionKind.Approval,
                $"Inspect the private checks at {HoldoutSuite.FileName(task.DataDirectory, version)} " +
                $"(SHA-256 {version}). They will run with your rights. Approve, Reject with a comment, or Stop.");
        }, token);
    }

    // The draft runs on the project's own base, so whatever else the agent changed cannot make it pass. A project
    // that fails one of its commands waits for the owner.
    private async Task CheckDraftAsync(FactoryTask task, CancellationToken token)
    {
        var attempt = task.LatestAttempt!;
        var versionId = attempt.VerificationVersionId!.Value;
        var pinned = await projects.GetVersionAsync(task.ProjectId, versionId, token);
        var source = pinned?.Settings.Source
            ?? throw new InvalidOperationException("The recorded settings have no repository.");
        var run = await runs.GetAsync(attempt.Id, token)
            ?? throw new InvalidOperationException("The attempt has no run.");

        var (draft, problem) = await SetupDraft.ReadAsync(run.CandidateRepository, attempt.CommitSha!, token);
        if (draft == null)
        {
            await ChangeAsync(task.Id, TaskStage.Checks, locked =>
            {
                var judged = locked.LatestAttempt!;
                judged.Verdict = Verdict.Failed;
                judged.VerdictReason = "DraftUnusable";
                locked.NextAttempt(judged.CommitSha!, SetupMessages.Unusable(problem!));
            }, token);
            return;
        }

        // The latest base, so that a fix the owner made since the last check counts.
        var report = await commits.CheckAsync(new CommitCheckRequest(task.ProjectId, versionId, source.Repository,
            source.Base, new CheckCommands(draft.Setup, [.. draft.Commands()], Timeout(source)) { RunAll = true },
            task.DataDirectory), token);

        var results = (report.Result.Steps ?? []).Skip(draft.Setup == null ? 0 : 1).ToList();
        var passing = results.Where(r => r.Succeeded).Select(r => r.Command).ToList();
        await ChangeAsync(task.Id, TaskStage.Checks, locked =>
        {
            var judged = locked.LatestAttempt!;
            judged.Verdict = report.Result.Verdict;
            judged.VerdictReason = report.Result.Reason;
            judged.CheckEvidence = report.EvidencePath;
            // Every failure goes to the owner. An agent told of one could make it pass by leaving the check out.
            if (report.Result.Verdict == Verdict.Inconclusive && report.Result.Reason != "NoChecks")
                locked.Ask(TaskQuestionKind.Check, $"The drafted commands could not be run ({report.Result.Reason}). " +
                    $"Evidence: {report.EvidencePath}. Retry, or stop the task?");
            else if (report.Result.Verdict == Verdict.Inconclusive)
                locked.Ask(TaskQuestionKind.Setup, SetupMessages.NothingToCheck(draft, report, locked.BaseSha!));
            else
            {
                var passed = report.Result.Verdict == Verdict.Passed;
                locked.Draft = (draft with
                {
                    Checks = passing,
                    Failing = draft.Failing?.Where(f => !passing.Contains(f.Command)).ToList()
                }).ToJson();
                locked.Ask(passed ? TaskQuestionKind.Approval : TaskQuestionKind.Failing,
                    passed ? SetupMessages.Proposal(report, draft, locked.BaseSha!)
                        : SetupMessages.Failing(report, draft, locked.BaseSha!, passing.Count > 0));
                locked.Stage = TaskStage.HumanReview;
            }
        }, token);
    }

    private static CheckCommands Commands(ProjectSource source)
        => new(source.Setup, source.Checks, Timeout(source));

    private static TimeSpan Timeout(ProjectSource source) => TimeSpan.FromMinutes(source.CommandTimeoutMinutes);

    private Task<bool> AskAsync(Guid taskId, TaskStage stage, TaskQuestionKind kind, string prompt,
        CancellationToken token)
        => ChangeAsync(taskId, stage, task => task.Ask(kind, prompt), token);

    // A short decision. False when the task was cancelled or has moved on while we worked.
    private async Task<bool> ChangeAsync(Guid taskId, TaskStage stage, Action<FactoryTask> change,
        CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var task = await db.LockFactoryTaskAsync(taskId, token);
        if (task is not { State: TaskState.Active } || task.Stage != stage)
            return false;
        change(task);
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return true;
    }
}
