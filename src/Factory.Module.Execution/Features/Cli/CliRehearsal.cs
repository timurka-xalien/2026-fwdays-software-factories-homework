using System.ComponentModel;
using Factory.Infrastructure.Local;
using Factory.Infrastructure.Messaging;
using Factory.Infrastructure.Persistence;
using Factory.Module.Execution.Contracts;
using Factory.Module.Execution.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Factory.Module.Execution.Features.Cli;

internal sealed class CliRehearsal(ExecutionDbContext db, IImplementationWorkspace workspace,
    IAttemptLaunchGate gate, IServiceScopeFactory scopes)
    : ICliRehearsal
{
    private enum RemoteAction { None, Push, Draft }

    public Task RunAsync(Guid attemptId, LocalRepository repository, DateTimeOffset deadline, CancellationToken token)
        => StartAsync(attemptId, repository, deadline, null, token);

    public Task RunCandidateAsync(Guid attemptId, LocalRepository repository, DateTimeOffset deadline, CancellationToken token)
        => StartAsync(attemptId, repository, deadline, Reconciliation.Pending, token);

    public Task RunToolAsync(Guid attemptId, LocalRepository repository, DateTimeOffset deadline, CancellationToken token)
        => StartAsync(attemptId, repository, deadline, Reconciliation.ToolPending, token);

    public Task RunPushAsync(Guid attemptId, LocalRepository repository, DateTimeOffset deadline, CancellationToken token)
        => StartAsync(attemptId, repository, deadline, Reconciliation.Pending, token, RemoteAction.Push);

    public Task RunDraftAsync(Guid attemptId, LocalRepository repository, DateTimeOffset deadline, CancellationToken token)
        => StartAsync(attemptId, repository, deadline, Reconciliation.Pending, token, RemoteAction.Draft);

    public async Task<ReconciledAttempt?> FindReconciledAsync(Guid taskId, Guid attemptId, CancellationToken token)
    {
        var run = await (from r in db.CliRuns.AsNoTracking()
                         join a in db.Attempts on r.AttemptId equals a.Id
                         where a.Id == attemptId && a.TaskId == taskId &&
                             (a.Outcome == AttemptOutcome.Interrupted || a.Outcome == AttemptOutcome.Completed)
                         select r).SingleOrDefaultAsync(token);
        return run switch
        {
            { Recovery: Reconciliation.Candidate, RecoveredSha: not null } =>
                new(run.RepositoryRoot, run.RecoveredSha, run.Publication == null && run.Draft == null &&
                    run.State is not (CliState.ToolExited or CliState.ToolTimedOut)),
            { Recovery: Reconciliation.NoCommit, RecoveredSha: null } => new(run.RepositoryRoot, null, false),
            _ => null
        };
    }

    private static string LaunchKey(Guid id) => $"factory.launch.{id:N}";

    private async Task StartAsync(Guid attemptId, LocalRepository repository, DateTimeOffset deadline,
        Reconciliation? recovery, CancellationToken token, RemoteAction remoteAction = RemoteAction.None)
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException();
        if (deadline <= DateTimeOffset.UtcNow)
            throw new ArgumentOutOfRangeException(nameof(deadline));

        // The claim must commit before process creation. Keep competing launches out of the
        // checkout and let a startup scan distinguish an active launch from an abandoned claim.
        await using var launching = await PostgresSessionLock.TryAcquireAsync(db, LaunchKey(attemptId), token);
        if (launching == null)
            return;

        var attempt = await db.Attempts.AsNoTracking().SingleAsync(a => a.Id == attemptId, token);
        // A duplicate invocation must not reopen an active writer's checkout.
        if (attempt.Outcome != null || await db.CliRuns.AnyAsync(r => r.AttemptId == attemptId, token))
            return;
        var sha = await workspace.ReadHeadAsync(repository, attempt.TaskId, token);
        var directory = await workspace.OpenAsync(repository, attempt.TaskId, sha, token);
        string? remoteStart = null;
        int? startingDraft = null;
        if (remoteAction != RemoteAction.None)
        {
            remoteStart = await FixtureRemote.ReadAsync(repository, attempt.TaskId, token);
            if (remoteStart != null && remoteStart != sha)
                throw new InvalidOperationException("The remote task branch already differs from the starting commit.");
            if (remoteAction == RemoteAction.Draft)
                startingDraft = await StartingDraftAsync(repository, attempt.TaskId, remoteStart, token);
        }
        else if (recovery != null && await LocalRepository.GitAsync(directory, token, "remote") != "")
            throw new InvalidOperationException("This rehearsal requires a fixture without remotes.");
        if (recovery != null && await LocalRepository.GitAsync(directory, token, "diff", "--cached", "--name-only") != "")
            throw new InvalidOperationException("Candidate rehearsal requires an empty index diff.");
        AttemptLaunch? launch;
        await using (var claim = await db.Database.BeginTransactionAsync(token))
        {
            // Serialize with the pure mock. Once committed, even an empty PID slot precludes another launch.
            var pending = await LockAttemptAsync(attemptId, token);
            if (pending.Outcome != null || await db.CliRuns.AnyAsync(r => r.AttemptId == attemptId, token))
                return;
            launch = await gate.AuthorizeAsync(pending.ToContract(), recovery == null ? null : sha, token);
            if (launch == null)
                return;
            db.CliRuns.Add(new CliRun
            {
                AttemptId = attemptId, RepositoryRoot = repository.Root, StartingSha = sha,
                Deadline = deadline.ToUniversalTime(),
                Draft = remoteAction == RemoteAction.Draft ? DraftState.Pending : null,
                StartingDraftNumber = startingDraft,
                Publication = remoteAction != RemoteAction.None ? PublicationState.Pending : null,
                RemoteStartingSha = remoteStart,
                Recovery = recovery
            });
            await db.SaveChangesAsync(token);
            await claim.CommitAsync(token);
        }
        await MonitorAsync(attemptId, directory, launch, token, launching);
    }

    private async Task<int?> StartingDraftAsync(LocalRepository repository, Guid taskId, string? remoteStart,
        CancellationToken token)
    {
        var previous = await (from r in db.CliRuns.AsNoTracking()
                              join a in db.Attempts on r.AttemptId equals a.Id
                              where a.TaskId == taskId && r.DraftNumber != null
                              orderby a.Number descending
                              select new { r.RepositoryRoot, r.DraftNumber }).FirstOrDefaultAsync(token);
        if (previous != null && previous.RepositoryRoot != repository.Root)
            throw new InvalidOperationException("The task draft belongs to another repository.");
        var draft = await FixtureDrafts.FindAsync(repository, taskId, remoteStart, previous?.DraftNumber, token);
        if (draft.Conflict)
            throw new InvalidOperationException("The task draft cannot be identified before launch.");
        return draft.Number;
    }

    public async Task RecoverPendingAsync(CancellationToken token)
    {
        var pending = await db.CliRuns.Where(r => r.State == CliState.Starting || r.State == CliState.Running ||
            r.State == CliState.WaitingForTool)
            .Select(r => r.AttemptId).ToArrayAsync(token);
        await Task.WhenAll(pending.Select(async id =>
        {
            await using var scope = scopes.CreateAsyncScope();
            var recovery = scope.ServiceProvider.GetRequiredService<CliRehearsal>();
            await recovery.MonitorAsync(id, launchDirectory: null, launch: null, token);
        }));
    }

    private async Task<Attempt> LockAttemptAsync(Guid id, CancellationToken token)
    {
        db.ChangeTracker.Clear();
        return await db.Attempts.FromSql($"""
            SELECT * FROM execution.attempts WHERE id = {id} FOR UPDATE
            """).SingleAsync(token);
    }

    private async Task MonitorAsync(Guid id, string? launchDirectory, AttemptLaunch? launch, CancellationToken token,
        PostgresSessionLock? launching = null)
    {
        CliProcess? agent = null;
        try
        {
            while (true)
            {
                // A short lock protects one observation. Never hold the transaction while waiting for the CLI.
                await using (var transaction = await db.Database.BeginTransactionAsync(token))
                {
                    var attempt = await LockAttemptAsync(id, token);
                    if (attempt.Outcome != null)
                        return;
                    var run = await db.CliRuns.SingleAsync(r => r.AttemptId == id, token);
                    if (run.State == CliState.Starting)
                    {
                        if (launchDirectory != null && launch != null)
                            agent = Launch(run, launchDirectory, launch);
                        else if (await db.Database.SqlQuery<bool>(
                            $"""SELECT pg_try_advisory_xact_lock(hashtextextended({LaunchKey(id)}, 0)) AS "Value" """)
                            .SingleAsync(token))
                            run.State = CliState.IdentityUncertain;
                        // Otherwise the launching session still owns this claim. Recheck on the next poll.
                    }
                    else if (run.State == CliState.Running)
                    {
                        Observe(run, ref agent);
                        if (OperatingSystem.IsLinux() && run.Recovery != Reconciliation.ToolPending &&
                            run.State is not (CliState.Running or CliState.IdentityUncertain) &&
                            !LinuxSession.ConfirmedEmpty(run))
                            run.State = CliState.IdentityUncertain;
                        if (run.Recovery == Reconciliation.ToolPending &&
                            run.State is CliState.ExitUnknown or CliState.NonzeroExit or CliState.TimedOut or
                                CliState.InvalidOutput or CliState.Completed)
                            run.State = CliState.WaitingForTool;
                    }

                    if (run.State == CliState.WaitingForTool)
                        run.State = ObserveTool(run);

                    if (run.State is not (CliState.Starting or CliState.Running or CliState.WaitingForTool))
                    {
                        if (run.Recovery is Reconciliation.Pending or Reconciliation.ToolPending)
                            await ReconcileAsync(attempt, run, token);
                        else if (run.Recovery == null && run.State == CliState.Completed &&
                            !await SameWorkspaceAsync(attempt, run, token))
                            run.State = CliState.WorkspaceChanged;
                        var outcome = run.State == CliState.Completed ? AttemptOutcome.Completed : AttemptOutcome.Interrupted;
                        attempt.Outcome = outcome;
                        var context = new EventContext(attempt.ProjectId, attempt.TaskId, attempt.TaskId, id,
                            attempt.RequestId, attempt.ConfigurationVersionId);
                        var report = new AttemptReported(outcome, ExpectsCandidate: run.Recovery != null);
                        EventWriter.StageForPublication(db, report, context);
                    }
                    await db.SaveChangesAsync(token);
                    await transaction.CommitAsync(token);
                    if (attempt.Outcome != null)
                        return;
                }
                if (launching != null)
                {
                    // The durable PID now protects the checkout. Return the connection before waiting.
                    await launching.DisposeAsync();
                    launching = null;
                }
                await Task.Delay(150, token);
            }
        }
        finally
        {
            agent?.Dispose(); // Controller shutdown releases the handle without stopping a surviving writer.
            db.ChangeTracker.Clear();
        }
    }

    private static CliProcess? Launch(CliRun run, string directory, AttemptLaunch launch)
    {
        if (run.Deadline <= DateTimeOffset.UtcNow)
        {
            run.State = CliState.LaunchFailed;
            return null;
        }

        CliProcess? agent = null;
        try
        {
            agent = ClaudeAdapter.Launch(directory, run, launch.Route, launch.Repair);
            (run.CreationFileTime, run.ImagePath) = agent.Identity();
            run.Pid = agent.Pid;
            run.State = CliState.Running;
            return agent;
        }
        catch (Exception error) when (error is Win32Exception or IOException or UnauthorizedAccessException or EntryPointNotFoundException)
        {
            run.State = agent == null && error is not UnidentifiedChildException
                ? CliState.LaunchFailed : CliState.IdentityUncertain;
            agent?.Dispose();
            return null;
        }
    }

    internal static void Observe(CliRun run, ref CliProcess? agent)
    {
        try
        {
            if (run.Pid is not > 0 || run.ImagePath == null || run.CreationFileTime == null ||
                !string.Equals(run.ImagePath, ClaudeAdapter.Image, CliProcess.PathComparison) ||
                (OperatingSystem.IsLinux() && !LinuxSession.SameScope(run)))
            {
                run.State = CliState.IdentityUncertain;
                return;
            }
            agent ??= CliProcess.Open(run.Pid.Value);
            if (agent == null || (agent is LinuxAgent && agent.WaitForExit(0) && agent.ExitCode() == null))
            {
                FinishUnknown(run);
                return;
            }

            // A surviving job can retain an exited CLI PID after Windows discards its image path.
            // Never authorize a stop or claim success from this observation. Check the live writer separately.
            if (run.Recovery == Reconciliation.ToolPending && agent is WindowsAgent windows && agent.ExitCode() is int exit)
            {
                if (agent.Pid != run.Pid || windows.CreationFileTime() != run.CreationFileTime ||
                    !string.Equals(run.ImagePath, ClaudeAdapter.Image, CliProcess.PathComparison))
                {
                    run.State = CliState.IdentityUncertain;
                    return;
                }
                run.ExitCode = exit;
                run.State = exit == 0 ? CliState.InvalidOutput : CliState.NonzeroExit;
                ClaudeAdapter.ReadOutput(run, final: true);
                return;
            }

            var identity = agent.Identity();
            if (agent.Pid != run.Pid || identity.Created != run.CreationFileTime ||
                !string.Equals(identity.Image, run.ImagePath, CliProcess.PathComparison) ||
                !string.Equals(identity.Image, ClaudeAdapter.Image, CliProcess.PathComparison))
            {
                run.State = CliState.IdentityUncertain;
                return;
            }

            run.ExitCode = agent.ExitCode();
            if (run.ExitCode == null && DateTimeOffset.UtcNow >= run.Deadline)
            {
                if (agent.Stop())
                    run.State = CliState.TimedOut;
                run.ExitCode = agent.ExitCode();
            }
            if (run.ExitCode == null && run.State == CliState.Running && agent.WaitForExit(0))
            {
                run.ExitCode = agent.ExitCode();
                if (run.ExitCode == null)
                {
                    FinishUnknown(run);
                    return;
                }
            }
            ClaudeAdapter.ReadOutput(run, final: run.ExitCode != null || run.State == CliState.TimedOut);
            if (run.State == CliState.Running && run.ExitCode != null)
            {
                run.State = run.ExitCode != 0 ? CliState.NonzeroExit :
                    run.CaptureGap || !run.SawSuccess ? CliState.InvalidOutput : CliState.Completed;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception or EntryPointNotFoundException)
        {
            run.State = CliState.IdentityUncertain;
        }

        static void FinishUnknown(CliRun run)
        {
            run.State = CliState.ExitUnknown;
            ClaudeAdapter.ReadOutput(run, final: true);
        }
    }

    // Only the explicit tool rehearsal can have a descendant. Never stop a PID from stdout alone.
    internal static CliState ObserveTool(CliRun run)
    {
        if (run.ToolPid is not > 0 || run.ToolPid == run.Pid || run.ToolCreationFileTime == null ||
            !string.Equals(run.ImagePath, ClaudeAdapter.Image, CliProcess.PathComparison))
            return CliState.ToolUncertain;

        try
        {
            if (OperatingSystem.IsLinux())
                return LinuxSession.ObserveTool(run, run.ToolPid.Value);

            using var job = WindowsJob.Open(run.AttemptId);
            using var tool = WindowsAgent.Open(run.ToolPid.Value);
            if (tool == null || tool.ExitCode() != null)
                return ConfirmEmptyJob();

            // A writer can exit between any two observations. Confirm both the handle and the job
            // before accepting an apparently empty group. Never use a second PID lookup to stop it.
            if (job == null || WindowsJob.ActiveProcesses(job) == 0)
                return tool.WaitForExit(200) ? ConfirmEmptyJob() : CliState.ToolUncertain;
            if (!tool.BelongsTo(job) || WindowsJob.ActiveProcesses(job) != 1)
                return tool.ExitCode() != null ? ConfirmEmptyJob() : CliState.ToolUncertain;

            (long Created, string Image) identity;
            try { identity = tool.Identity(); }
            catch (Win32Exception) when (tool.WaitForExit(200))
            {
                return ConfirmEmptyJob();
            }
            if (identity.Created != run.ToolCreationFileTime ||
                !string.Equals(identity.Image, ClaudeAdapter.Image, CliProcess.PathComparison))
                return CliState.ToolUncertain;

            if (DateTimeOffset.UtcNow < run.Deadline)
                return CliState.WaitingForTool;

            var stopped = tool.Stop();
            return ConfirmEmptyJob(stopped);

            CliState ConfirmEmptyJob(bool stopped = false)
            {
                if (job != null && WindowsJob.ActiveProcesses(job) != 0)
                    return CliState.ToolUncertain;
                return stopped ? CliState.ToolTimedOut : CliState.ToolExited;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception or EntryPointNotFoundException)
        {
            return CliState.ToolUncertain;
        }
    }

    private async Task ReconcileAsync(Attempt attempt, CliRun run, CancellationToken token)
    {
        run.Recovery = Reconciliation.Uncertain;
        if (run.Draft != null)
            run.Draft = DraftState.Unknown;
        if (run.Publication != null)
            run.Publication = PublicationState.Unknown;
        // A tool-enabled run must first establish that no writer remains.
        if (run.State is not (CliState.Completed or CliState.NonzeroExit or CliState.InvalidOutput or CliState.TimedOut or
            CliState.ExitUnknown or CliState.ToolExited or CliState.ToolTimedOut))
            return;
        try
        {
            var repository = new LocalRepository(run.RepositoryRoot);
            var head = await workspace.ReadHeadAsync(repository, attempt.TaskId, token);
            LocalRepository.RequireCommitId(head);
            if (run.Publication != null)
            {
                run.RemoteObservedSha = await FixtureRemote.ReadAsync(repository, attempt.TaskId, token);
                var movedToNewHead = head != run.StartingSha && run.RemoteObservedSha == head;
                if (run.RemoteObservedSha != run.RemoteStartingSha && !movedToNewHead)
                {
                    run.Publication = PublicationState.Unexpected;
                    return;
                }
            }
            else if (await LocalRepository.GitAsync(repository.Owner, token, "remote") != "")
                return;

            if (head == run.StartingSha)
            {
                if (run.Publication != null)
                    run.Publication = PublicationState.Unchanged;
                if (!await CheckDraftAsync(repository, attempt.TaskId, run, token))
                    return;
                run.Recovery = Reconciliation.NoCommit;
                return;
            }

            // %P includes every parent. An extra parent, another commit, or duplicate trailer fails this comparison.
            var provenance = await LocalRepository.GitAsync(repository.Owner, token, "show", "-s",
                "--format=%P%n%(trailers:key=Factory-Attempt,valueonly)", head);
            if (provenance != $"{run.StartingSha}\n{attempt.Id:N}" ||
                await workspace.ReadHeadAsync(repository, attempt.TaskId, token) != head)
                return;

            if (run.Publication != null)
                run.Publication = run.RemoteObservedSha == head ? PublicationState.AtCandidate : PublicationState.Unconfirmed;
            if (!await CheckDraftAsync(repository, attempt.TaskId, run, token))
                return;
            run.RecoveredSha = head;
            run.Recovery = Reconciliation.Candidate;
        }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException
            or TimeoutException or Win32Exception)
        {
            // Preserve the process outcome. An unreadable workspace cannot authorize a retry.
        }
    }

    private static async Task<bool> CheckDraftAsync(LocalRepository repository, Guid taskId, CliRun run,
        CancellationToken token)
    {
        if (run.Draft == null)
            return true;

        var draft = await FixtureDrafts.FindAsync(repository, taskId, run.RemoteObservedSha, run.StartingDraftNumber, token);
        if (draft.Conflict)
        {
            run.Draft = DraftState.Conflict;
            return false;
        }

        run.DraftNumber = draft.Number;
        run.Draft = run.Publication switch
        {
            PublicationState.AtCandidate when draft.Number != null => DraftState.AtCandidate,
            PublicationState.Unchanged => DraftState.Unchanged,
            _ => DraftState.Unconfirmed
        };
        return true;
    }

    private async Task<bool> SameWorkspaceAsync(Attempt attempt, CliRun run, CancellationToken token)
    {
        try
        {
            // This read-only fixture has no permission to change HEAD or contact a remote.
            return await workspace.ReadHeadAsync(new LocalRepository(run.RepositoryRoot), attempt.TaskId, token)
                == run.StartingSha;
        }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException
            or TimeoutException or Win32Exception)
        {
            return false;
        }
    }
}
