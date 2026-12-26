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
        CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        if (!Enum.IsDefined(kind))
            throw new ArgumentException("Unknown task kind.", nameof(kind));
        var current = await projects.GetCurrentAsync(projectId, token)
            ?? throw new KeyNotFoundException($"No active project with ID {projectId}.");
        if (current.Settings is not { Source: not null, Verification: VerificationProfile.ProjectCommandsV1 })
            throw new ArgumentException("The project needs a repository and check commands.", nameof(projectId));

        var task = new FactoryTask
        {
            ProjectId = projectId, CreatedVersionId = current.VersionId, Kind = kind, Text = text,
            DataDirectory = Path.GetFullPath(dataDirectory)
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
                current?.CommitSha, attempt.Verdict?.ToString(), attempt.VerdictReason, report?.EvidencePath,
                current?.Model, current?.CostUsd, current?.InputTokens, current?.OutputTokens,
                current?.RunDirectory));
        }
        var question = task.OpenQuestion;
        return new(task.Id, task.ProjectId, task.Kind, task.Text, task.Stage, task.State, task.CreatedAt,
            task.BaseSha, task.BaselineEvidence,
            task.Stage == TaskStage.Done ? task.LatestAttempt!.CommitSha : null, run?.CandidateRepository,
            $"factory/{task.Id:N}",
            question == null ? null : new(question.Id, question.Kind, question.Prompt), attempts);
    }

    public async Task<IReadOnlyList<TaskSummary>> ListAsync(CancellationToken token)
    {
        var tasks = await db.FactoryTasks.AsNoTracking().OrderBy(t => t.CreatedAt).ToListAsync(token);
        return tasks.Select(t => new TaskSummary(t.Id, t.ProjectId, t.Kind, Title(t.Text), t.Stage, t.State,
            t.CreatedAt)).ToList();
    }

    public async Task<AnswerResult> AnswerAsync(Guid taskId, Guid questionId, TaskAnswer answer,
        CancellationToken token)
    {
        if (!Enum.IsDefined(answer))
            throw new ArgumentOutOfRangeException(nameof(answer));
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var task = await db.LockFactoryTaskAsync(taskId, token);
        var question = task?.Questions.SingleOrDefault(q => q.Id == questionId);
        if (task is null || question is null)
            return AnswerResult.QuestionNotFound;
        if (question.Answer != null || task.OpenQuestion != question)
            return AnswerResult.AlreadyResolved;
        var current = await projects.GetCurrentAsync(task.ProjectId, token);
        if (current is null && answer == TaskAnswer.Retry)
            return AnswerResult.ProjectInactive;

        question.Answer = answer;
        question.AnswerVersionId = current?.VersionId;
        question.AnsweredAt = DateTimeOffset.UtcNow;
        if (answer == TaskAnswer.Stop)
            task.State = TaskState.Cancelled;
        else
            Resume(task, question.Kind);
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        db.ChangeTracker.Clear();
        return AnswerResult.Applied;
    }

    private static void Resume(FactoryTask task, TaskQuestionKind kind)
    {
        task.State = TaskState.Active;
        var latest = task.LatestAttempt;
        if (kind == TaskQuestionKind.AttemptLimit)
            task.GrantedAttempts++;
        else if (kind == TaskQuestionKind.Check)
        {
            // The same commit is judged again, and the earlier report stays.
            latest!.CheckId = Guid.CreateVersion7();
            latest.Verdict = null;
            latest.VerdictReason = null;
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
