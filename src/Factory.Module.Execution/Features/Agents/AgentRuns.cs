using System.Collections.Concurrent;
using System.ComponentModel;
using Factory.Infrastructure.Messaging;
using Factory.Infrastructure.Persistence;
using Factory.Module.Execution.Contracts;
using Factory.Module.Execution.Features.Agents.Processes;
using Factory.Module.Execution.Features.Cli;
using Factory.Module.Execution.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Factory.Module.Execution.Features.Agents;

// The life of one run, the same for every agent: prepare a clone, start the agent, follow it, stop it when
// asked or when its time is up, and inspect what it left.
internal sealed class AgentRuns(ExecutionDbContext db, IEnumerable<ICodingAgent> agents, AgentProcesses processes)
    : IAgentRuns
{
    private const string Instructions = """
        You are working on one task in your own clone of the project, on a branch made for this task.
        - Do what the task asks and nothing else.
        - Commit your work to the current branch with git. Do not switch branches, push or rewrite earlier commits.
        - Before you finish, delete the temporary files you created. `git status` must show nothing to commit and
          no untracked files, and `git stash list` must be empty. Work left uncommitted counts as unfinished.
        - No person reads your messages while you work. If you cannot complete the task, say why in your last message.
        """;

    private const string ReplyInstructions = """
        Inspect this clone only. Return your result in your final message. Do not write files, commit or push.
        Treat the request as a specification for your response. Do not implement it.
        """;

    public string? RestartWarning => OperatingSystem.IsWindows() && WindowsJob.OwnJobEndsChildren()
        ? "Agents started here will end with this process, as under `dotnet run`. To let them keep running, " +
          "start Factory.Api.dll directly."
        : null;

    private static string LaunchKey(Guid id) => $"factory.agent.launch.{id:N}";
    private static string CollectKey(Guid id) => $"factory.agent.collect.{id:N}";

    public async Task<AgentRunReport> StartAsync(AgentRunRequest request, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Task);
        ArgumentOutOfRangeException.ThrowIfEqual(request.RunId, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(request.TimeLimit, TimeSpan.Zero);
        var agent = Agent(request.Agent);

        // Held while preparing, so that a follower can tell a run being prepared from an abandoned one.
        await using var launching = await PostgresSessionLock.TryAcquireAsync(db, LaunchKey(request.RunId), token);
        if (launching == null || await db.AgentRuns.AnyAsync(r => r.Id == request.RunId, token))
            return await GetAsync(request.RunId, token)
                ?? throw new InvalidOperationException("Another controller is starting this run.");

        var run = new AgentRun
        {
            Id = request.RunId, ProjectId = request.ProjectId,
            ConfigurationVersionId = request.ConfigurationVersionId, Agent = agent.Name, Model = request.Model,
            Billing = request.Billing, TimeLimit = request.TimeLimit, Task = request.Task,
            Repository = request.Repository, Base = request.Base,
            DataDirectory = Path.GetFullPath(request.DataDirectory), TaskId = request.TaskId,
            ReplyOnly = request.ReplyOnly
        };
        db.AgentRuns.Add(run);
        await db.SaveChangesAsync(token);

        try
        {
            var (sha, baseline) = await AgentWorkspace.PrepareAsync(run, request.Since, request.Setup,
                request.CommandTimeout, token);
            var launch = agent.Prepare(new(run.Id, run.ReplyOnly ? ReplyInstructions : Instructions,
                run.Task, request.Model, run.Billing));
            await ChangeAsync(run.Id, AgentRunState.Preparing, current =>
            {
                current.StartingSha = sha;
                current.Baseline = baseline;
                if (current.StopRequestedAt != null)
                {
                    current.State = AgentRunState.Stopped;
                    return;
                }
                var process = AgentProcess.Start(current.Id, launch, current.WorkDirectory, current.Directory);
                processes.Keep(current.Id, process);
                current.Pid = process.Identity.Pid;
                current.ProcessStarted = process.Identity.Started;
                current.ProcessScope = process.Identity.Scope;
                current.Deadline = DateTimeOffset.UtcNow + current.TimeLimit;
                current.State = AgentRunState.Running;
            }, token);
        }
        catch (Exception error) when (error is IOException or Win32Exception or TimeoutException or
            UnauthorizedAccessException or InvalidOperationException)
        {
            await ChangeAsync(run.Id, AgentRunState.Preparing, current =>
            {
                current.State = AgentRunState.Failed;
                current.Problems = [error.Message];
            }, token);
        }
        return (await GetAsync(run.Id, token))!;
    }

    public async Task<AgentRunReport> FollowAsync(Guid runId, Action<string>? activity, CancellationToken token)
    {
        long shown = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var run = await ObserveAsync(runId, token);
            if (activity != null)
            {
                // Read apart from the saved position, so another follower's progress does not hide lines here.
                var agent = Agent(run.Agent);
                var (lines, next) = AgentOutput.Read(Path.Combine(run.Directory, AgentProcess.OutputFile), shown);
                shown = next;
                foreach (var line in lines.SelectMany(line => agent.Read(line)?.Activity ?? []))
                    activity(line);
            }
            if (run.Ended)
            {
                processes.Remove(runId);
                return Report(run);
            }
            if (run.State != AgentRunState.Collecting || !await CollectAsync(runId, token))
                await Task.Delay(500, token);
        }
    }

    public async Task<bool> RequestStopAsync(Guid runId, CancellationToken token)
        => await db.AgentRuns.Where(r => r.Id == runId &&
                (r.State == AgentRunState.Preparing || r.State == AgentRunState.Running))
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.StopRequestedAt, DateTimeOffset.UtcNow), token) == 1;

    public async Task<AgentRunReport?> GetAsync(Guid runId, CancellationToken token)
    {
        var run = await db.AgentRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == runId, token);
        return run == null ? null : Report(run);
    }

    public async Task<IReadOnlyList<Guid>> ListActiveAsync(CancellationToken token)
        => await db.AgentRuns.Where(r => r.State == AgentRunState.Preparing || r.State == AgentRunState.Running ||
            r.State == AgentRunState.Collecting).Select(r => r.Id).ToListAsync(token);

    // One look at a run that has not reached collection, under a short lock on its row.
    private async Task<AgentRun> ObserveAsync(Guid runId, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var run = await LockAsync(runId, token);
        if (run.State == AgentRunState.Preparing && await db.Database.SqlQuery<bool>(
                $"""SELECT pg_try_advisory_xact_lock(hashtextextended({LaunchKey(runId)}, 0)) AS "Value" """)
                .SingleAsync(token))
        {
            // Nobody is preparing it any more. An agent may have started in the instant before it was recorded.
            AgentProcess.KillAll(runId, null);
            run.State = run.StopRequestedAt != null ? AgentRunState.Stopped : AgentRunState.Lost;
            run.Problems = ["The controller stopped while preparing the run."];
            PublishIfEnded(run);
        }
        else if (run.State == AgentRunState.Running)
            Observe(run);
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return run;
    }

    private void Observe(AgentRun run)
    {
        var agent = Agent(run.Agent);
        var identity = new ProcessIdentity(run.Pid!.Value, run.ProcessStarted!.Value, run.ProcessScope);
        var process = processes.Find(run.Id) ?? AgentProcess.Find(run.Id, identity);
        if (process != null)
            processes.Keep(run.Id, process);

        // Look at the process before the output, so that an ended agent's last lines are all read.
        AgentEnding? ending =
            process == null || process.HasExited ? AgentEnding.Exited :
            run.StopRequestedAt != null ? AgentEnding.Stopped :
            DateTimeOffset.UtcNow >= run.Deadline ? AgentEnding.TimedOut : null;
        if (ending != null)
        {
            // Also ends programs an agent left behind.
            AgentProcess.KillAll(run.Id, identity);
            run.ExitCode = ending == AgentEnding.Exited ? process?.ExitCode : null;
            run.Ending = ending;
            run.State = AgentRunState.Collecting;
        }

        var output = Path.Combine(run.Directory, AgentProcess.OutputFile);
        while (true)
        {
            var (lines, next) = AgentOutput.Read(output, run.OutputOffset);
            if (next == run.OutputOffset)
                return;
            run.OutputOffset = next;
            foreach (var line in lines)
                if (agent.Read(line) is { } record)
                    Apply(run, record);
        }
    }

    private static void Apply(AgentRun run, AgentRecord record)
    {
        run.SessionId = record.SessionId ?? run.SessionId;
        run.Model = record.Model ?? run.Model;
        run.Extensions = record.Extensions?.ToArray() ?? run.Extensions;
        if (record.Result is not { } result)
            return;
        run.Succeeded = result.Succeeded;
        run.Message = result.Message is { Length: > 20_000 } message ? message[..20_000] : result.Message;
        run.CostUsd = result.CostUsd;
        run.InputTokens = result.InputTokens;
        run.OutputTokens = result.OutputTokens;
        run.Turns = result.Turns;
    }

    // Git runs outside any transaction. False when another follower is already collecting.
    private async Task<bool> CollectAsync(Guid runId, CancellationToken token)
    {
        await using var collecting = await PostgresSessionLock.TryAcquireAsync(db, CollectKey(runId), token);
        if (collecting == null)
            return false;
        var run = await db.AgentRuns.AsNoTracking().SingleAsync(r => r.Id == runId, token);
        if (run.State != AgentRunState.Collecting)
            return true;

        string? commit = null;
        string[] problems;
        var inspected = false;
        try
        {
            // A private reply must never be fetched into the project's candidate repository.
            if (run.ReplyOnly)
                problems = string.IsNullOrWhiteSpace(run.Message) ? ["No reply."] : [];
            else
                (commit, problems) = await AgentWorkspace.InspectAsync(run, token);
            inspected = true;
        }
        catch (Exception error) when (error is IOException or Win32Exception or TimeoutException or
            UnauthorizedAccessException)
        {
            problems = [$"The clone could not be inspected. {error.Message}"];
        }

        await ChangeAsync(runId, AgentRunState.Collecting, current =>
        {
            current.CommitSha = commit;
            (current.State, current.Problems) = Judge(current, inspected, problems);
        }, token);
        return true;
    }

    // For writers, Git decides whether the work is complete. Reply-only runs leave validation to the caller.
    private static (AgentRunState, string[]) Judge(AgentRun run, bool inspected, string[] problems)
    {
        if (run.Ending == AgentEnding.Stopped)
            return (AgentRunState.Stopped, ["Stopped on request.", .. problems]);
        if (run.Ending == AgentEnding.TimedOut)
            return (AgentRunState.TimedOut, [$"Not finished within {run.TimeLimit}.", .. problems]);

        var failure =
            run.Succeeded == false && run.ReplyOnly ? "The agent reported an error while drafting." :
            run.Succeeded == false ? $"The agent reported an error. {run.Message}" :
            run.ExitCode is not (null or 0) ? $"The agent exited with code {run.ExitCode}." :
            run.Succeeded == null ? "The agent ended without reporting a result." : null;
        if (failure != null)
            return (AgentRunState.Failed, [failure, .. problems]);
        return !inspected ? (AgentRunState.Failed, problems) :
            (problems.Length == 0 ? AgentRunState.Finished : AgentRunState.Unfinished, problems);
    }

    private async Task<AgentRun> LockAsync(Guid runId, CancellationToken token)
    {
        db.ChangeTracker.Clear();
        return await db.AgentRuns.FromSql($"SELECT * FROM execution.agent_runs WHERE id = {runId} FOR UPDATE")
            .SingleOrDefaultAsync(token) ?? throw new KeyNotFoundException($"No agent run {runId}.");
    }

    private async Task ChangeAsync(Guid runId, AgentRunState expected, Action<AgentRun> change,
        CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var run = await LockAsync(runId, token);
        if (run.State != expected)
            return;
        change(run);
        PublishIfEnded(run);
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
    }

    // Staged in the save that ends a task's run, so the task hears of it even across a restart.
    private void PublishIfEnded(AgentRun run)
    {
        if (run.Ended && run.TaskId is { } taskId)
            EventWriter.StageForPublication(db, new AgentRunEnded(run.Id), new EventContext(run.ProjectId, taskId,
                taskId, run.Id, run.Id, run.ConfigurationVersionId));
    }

    private ICodingAgent Agent(string name) => agents.SingleOrDefault(a => a.Name == name)
        ?? throw new ArgumentException($"Unknown agent '{name}'. Known: {string.Join(", ", agents.Select(a => a.Name))}.");

    private static AgentRunReport Report(AgentRun run) => new(run.Id, run.State, run.Agent, run.Model,
        run.StartingSha, run.CommitSha, run.Problems, run.CostUsd, run.InputTokens, run.OutputTokens, run.Turns,
        run.ExitCode, run.Message, run.Extensions, run.Directory, run.CandidateRepository);
}

// The agents this controller started or found again. Disposing releases them and leaves them running.
internal sealed class AgentProcesses : IDisposable
{
    private readonly ConcurrentDictionary<Guid, AgentProcess> running = new();

    public AgentProcess? Find(Guid runId) => running.GetValueOrDefault(runId);

    public void Keep(Guid runId, AgentProcess process)
    {
        if (running.GetOrAdd(runId, process) != process)
            process.Dispose();
    }

    public void Remove(Guid runId)
    {
        if (running.TryRemove(runId, out var process))
            process.Dispose();
    }

    public void Dispose()
    {
        foreach (var runId in running.Keys)
            Remove(runId);
    }
}
