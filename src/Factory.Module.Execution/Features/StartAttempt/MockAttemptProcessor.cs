using Factory.Infrastructure.Messaging;
using Factory.Module.Execution.Contracts;
using Factory.Module.Execution.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Factory.Module.Execution.Features.StartAttempt;

internal sealed class MockAttemptProcessor(ExecutionDbContext db, IAgentRunner runner,
    IAttemptLaunchGate gate, ILogger<MockAttemptProcessor> logger)
    : IMockAttemptProcessor
{
    public async Task RunPendingAsync(CancellationToken token)
    {
        var pending = await db.Attempts.Where(a => a.Outcome == null).Select(a => a.Id).ToListAsync(token);
        foreach (var id in pending)
        {
            try
            {
                await RunAsync(id, token);
            }
            catch (Exception error) when (!token.IsCancellationRequested)
            {
                logger.LogError("Mock attempt {AttemptId} failed ({ErrorType}). Will retry.", id, error.GetType().Name);
            }
            finally
            {
                db.ChangeTracker.Clear();
            }
        }
    }

    private async Task RunAsync(Guid id, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var attempt = await db.Attempts.FromSql($"""
            SELECT * FROM execution.attempts WHERE id = {id} AND outcome IS NULL FOR UPDATE SKIP LOCKED
            """).SingleOrDefaultAsync(token);
        if (attempt is null || await db.CliRuns.AnyAsync(r => r.AttemptId == id, token))
            return;

        var registered = attempt.ToContract();
        if (await gate.AuthorizeAsync(registered, writerStartingSha: null, token) is not { } launch)
            return;

        // Only a side-effect-free mock can run inside this transaction.
        var outcome = runner.Run(registered, launch.Route);
        if (!Enum.IsDefined(outcome))
            throw new InvalidOperationException("Unknown runner outcome.");
        attempt.Outcome = outcome;
        var context = new EventContext(attempt.ProjectId, attempt.TaskId, attempt.TaskId, attempt.Id,
            attempt.RequestId, attempt.ConfigurationVersionId);
        EventWriter.StageForPublication(db, new AttemptReported(outcome), context);
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
    }
}
