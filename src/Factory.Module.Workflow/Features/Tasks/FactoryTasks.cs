using Factory.Module.Execution.Contracts;
using Factory.Module.Projects.Contracts;
using Factory.Module.Verification.Contracts;
using Factory.Module.Workflow.Contracts;
using Factory.Module.Workflow.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Factory.Module.Workflow.Features.Tasks;

// What a person does with tasks. What the factory does with them is in TaskAdvance and the event handlers.
internal sealed class FactoryTasks(WorkflowDbContext db, IProjectRegistry projects, IAgentRuns runs,
    ICandidateVerifier verifier, TaskAdvance advance) : IFactoryTasks
{
    public async Task<Guid> CreateAsync(Guid projectId, TaskKind kind, string text, string dataDirectory,
        CancellationToken token, Guid? holdoutTaskId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        if (!Enum.IsDefined(kind))
            throw new ArgumentException("Unknown task kind.", nameof(kind));
        string? version = null;
        if (holdoutTaskId is Guid draftId)
        {
            var draft = await db.FactoryTasks.AsNoTracking().SingleOrDefaultAsync(t => t.Id == draftId, token);
            if (kind != TaskKind.Code || draft is not { Kind: TaskKind.Holdout, Stage: TaskStage.Done,
                    Draft: not null } || draft.ProjectId != projectId || text != "" && text != draft.Text)
                throw new ArgumentException("Use an approved holdout for this project and the same request.");
            text = draft.Text;
            version = draft.Draft;
            if (await HoldoutSuite.LoadAsync(dataDirectory, version, token) == null)
                throw new ArgumentException("The approved holdout is missing or changed.");
        }
        if (kind != TaskKind.Setup)
            ArgumentException.ThrowIfNullOrWhiteSpace(text);
        var current = await projects.GetCurrentAsync(projectId, token)
            ?? throw new KeyNotFoundException($"No active project with ID {projectId}.");
        if (current.Settings is not { Source: not null, Verification: VerificationProfile.ProjectCommandsV1 })
            throw new ArgumentException("The project needs a repository.", nameof(projectId));
        if (kind == TaskKind.Code && current.Settings.Source.Checks.Count == 0)
            throw new ArgumentException("The project has no check commands yet. Create a Setup task first.",
                nameof(projectId));

        var task = new FactoryTask
        {
            ProjectId = projectId, CreatedVersionId = current.VersionId, Kind = kind, Text = text,
            DataDirectory = Path.GetFullPath(dataDirectory), HoldoutTaskId = holdoutTaskId, HoldoutVersion = version
        };
        db.FactoryTasks.Add(task);
        await db.SaveChangesAsync(token);
        db.ChangeTracker.Clear();
        return task.Id;
    }

    public async Task<TaskDetails?> GetAsync(Guid taskId, CancellationToken token)
    {
        var task = await db.FactoryTasks.AsNoTracking().Include(t => t.Attempts).Include(t => t.Questions)
            .AsSplitQuery().SingleOrDefaultAsync(t => t.Id == taskId, token);
        if (task == null)
            return null;

        var attempts = new List<TaskAttemptDetails>();
        AgentRunReport? run = null;
        foreach (var attempt in task.Attempts.OrderBy(a => a.Number))
        {
            var current = await runs.GetAsync(attempt.Id, token);
            run = current ?? run;
            var report = await verifier.FindAsync(attempt.CheckId, token);
            attempts.Add(new(attempt.Id, attempt.Number, current?.State.ToString(), current?.Problems ?? [],
                current?.CommitSha, attempt.Verdict?.ToString(), attempt.VerdictReason,
                report?.EvidencePath ?? attempt.CheckEvidence,
                current?.Model, current?.CostUsd, current?.InputTokens, current?.OutputTokens,
                current?.RunDirectory));
        }
        var question = task.OpenQuestion;
        return new(task.Id, task.ProjectId, task.Kind, task.Text, task.Stage, task.State, task.CreatedAt,
            task.BaseSha, task.BaselineEvidence,
            task.Stage == TaskStage.Done ? task.LatestAttempt!.CommitSha : null,
            task.Kind == TaskKind.Holdout ? null : run?.CandidateRepository,
            $"factory/{task.Id:N}",
            question == null ? null : new(question.Id, question.Kind, question.Prompt), attempts,
            task.HoldoutTaskId, task.Kind == TaskKind.Holdout ? task.Draft : task.HoldoutVersion);
    }

    public async Task<IReadOnlyList<TaskSummary>> ListAsync(CancellationToken token)
    {
        var tasks = await db.FactoryTasks.AsNoTracking().OrderBy(t => t.CreatedAt).ToListAsync(token);
        return tasks.Select(t => new TaskSummary(t.Id, t.ProjectId, t.Kind, Title(t.Text), t.Stage, t.State,
            t.CreatedAt)).ToList();
    }

    public async Task<AnswerResult> AnswerAsync(Guid taskId, Guid questionId, TaskAnswer answer, string? comment,
        CancellationToken token)
    {
        if (!Enum.IsDefined(answer))
            throw new ArgumentOutOfRangeException(nameof(answer));
        comment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();
        if (answer == TaskAnswer.Reject && comment == null)
            throw new ArgumentException("Say in a comment what to change.", nameof(comment));
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var task = await db.LockFactoryTaskAsync(taskId, token);
        var question = task?.Questions.SingleOrDefault(q => q.Id == questionId);
        if (task is null || question is null)
            return AnswerResult.QuestionNotFound;
        if (question.Answer != null || task.OpenQuestion != question)
            return AnswerResult.AlreadyResolved;
        var allowed = answer == TaskAnswer.Stop || question.Kind switch
        {
            TaskQuestionKind.Approval => answer is TaskAnswer.Approve or TaskAnswer.Reject,
            TaskQuestionKind.Failing => answer is TaskAnswer.Retry or TaskAnswer.Reject ||
                // Something must be left to check.
                answer == TaskAnswer.DropFailing && SetupDraft.FromJson(task.Draft!).Checks.Count > 0,
            _ => answer == TaskAnswer.Retry
        };
        if (!allowed)
            return AnswerResult.AnswerNotAllowed;
        var current = await projects.GetCurrentAsync(task.ProjectId, token);
        if (current is null && answer != TaskAnswer.Stop)
            return AnswerResult.ProjectInactive;

        question.Answer = answer;
        question.Comment = comment;
        question.AnswerVersionId = current?.VersionId;
        question.AnsweredAt = DateTimeOffset.UtcNow;
        if (answer == TaskAnswer.Stop)
            task.State = TaskState.Cancelled;
        else if (answer is TaskAnswer.Approve or TaskAnswer.DropFailing)
        {
            if (task.Kind == TaskKind.Holdout)
            {
                if (await HoldoutSuite.LoadAsync(task.DataDirectory, task.Draft!, token) == null)
                    throw new ArgumentException("The proposed holdout is missing or changed. Reject to redraft.");
            }
            else
                question.AnswerVersionId = await SaveSetupAsync(task, current!, token);
            task.State = TaskState.Active;
            task.Stage = TaskStage.Done;
        }
        else
            Resume(task, question, answer, comment);
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        db.ChangeTracker.Clear();
        return AnswerResult.Applied;
    }

    // The projects module saves apart from this task. If the controller dies in between, approving again finds
    // the same commands already saved and adds no version.
    private async Task<Guid> SaveSetupAsync(FactoryTask task, ProjectConfiguration current, CancellationToken token)
    {
        var drafted = SetupDraft.FromJson(task.Draft!);
        var tried = await projects.GetVersionAsync(task.ProjectId, task.LatestAttempt!.VerificationVersionId!.Value,
            token);
        if (current.Settings.Source is not { } source || source.Repository != tried!.Settings.Source!.Repository ||
            source.Base != tried.Settings.Source.Base)
            throw new ArgumentException(
                "The project's repository or base changed since these commands ran. Reject to draft them again.");
        var saved = await projects.UpdateSettingsAsync(task.ProjectId, current.VersionId, current.Settings with
        {
            Source = source with { Setup = drafted.Setup, Checks = drafted.Checks }
        }, token);
        return saved.VersionId;
    }

    private static void Resume(FactoryTask task, TaskQuestion question, TaskAnswer answer, string? comment)
    {
        var kind = question.Kind;
        task.State = TaskState.Active;
        var latest = task.LatestAttempt;
        if (answer == TaskAnswer.Reject || kind == TaskQuestionKind.Setup)
        {
            // A person asked for this attempt, so it does not use up the limit.
            task.Draft = null;
            task.GrantedAttempts++;
            if (task.Kind == TaskKind.Holdout)
                task.NextAttempt(task.BaseSha!, $"The owner rejected the draft. Draft again. Owner feedback: {comment}");
            else
                task.NextAttempt(latest!.CommitSha!, SetupMessages.SentBack(comment, question.Prompt));
        }
        else if (kind == TaskQuestionKind.AttemptLimit)
            task.GrantedAttempts++;
        else if (kind is TaskQuestionKind.Check or TaskQuestionKind.Failing)
        {
            // The same commit is judged again, and the earlier report stays.
            latest!.CheckId = Guid.CreateVersion7();
            latest.Verdict = null;
            latest.VerdictReason = null;
            latest.CheckEvidence = null;
            task.Stage = TaskStage.Checks;
        }
        else if (task.Stage == TaskStage.InProgress && latest is { RunState: not null })
            // That run is over, so retrying means another one.
            task.NextAttempt(latest.SinceSha, latest.CheckFailure);
    }

    public async Task<bool> CancelAsync(Guid taskId, CancellationToken token)
    {
        TaskAttempt? attempt;
        await using (var transaction = await db.Database.BeginTransactionAsync(token))
        {
            var task = await db.LockFactoryTaskAsync(taskId, token);
            if (task is null || task.Stage == TaskStage.Done || task.State == TaskState.Cancelled)
                return false;
            task.State = TaskState.Cancelled;
            attempt = task.LatestAttempt;
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
        }
        db.ChangeTracker.Clear();
        if (attempt is { RunState: null })
            await runs.RequestStopAsync(attempt.Id, token);
        return true;
    }

    public Task AdvanceAsync(CancellationToken token) => advance.AdvancePendingAsync(token);

    private static string Title(string text)
    {
        var line = text.Trim().Split('\n')[0].Trim();
        return line.Length > 80 ? line[..80] + "..." : line;
    }
}
