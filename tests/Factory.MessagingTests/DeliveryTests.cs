using Factory.Infrastructure.Messaging;
using Factory.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Factory.MessagingTests;

public class DeliveryTests : PostgresFixture
{
    private readonly EventContext context = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
        Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
    private readonly AttemptCompleted completion = new("0123456789abcdef0123456789abcdef01234567");

    private async Task<Guid> PublishAsync()
    {
        await using var db = OpenContext();
        var id = EventWriter.StageForPublication(db, completion, context);
        await db.SaveChangesAsync();
        return id;
    }

    [PostgresFact]
    public async Task History_failure_rolls_back_completion_and_outbox_then_retry_commits_one_envelope()
    {
        await using (var seed = OpenContext())
        {
            seed.Attempts.Add(new Attempt { Id = context.AttemptId!.Value });
            await seed.SaveChangesAsync();
        }

        // Check at commit so the state update and both inserts have already been sent to PostgreSQL.
        await ExecuteAsync("""
            ALTER TABLE infrastructure.event_log ADD CONSTRAINT force_failure
            FOREIGN KEY (message_id) REFERENCES fixture.requests (attempt_id) DEFERRABLE INITIALLY DEFERRED
            """);
        await using (var db = OpenContext())
        {
            (await db.Attempts.SingleAsync()).Completed = true;
            EventWriter.StageForPublication(db, completion, context);
            await AssertUnpublishedAsync();
            var error = await Record.ExceptionAsync(() => db.SaveChangesAsync());
            Assert.Equal("force_failure", Assert.IsType<PostgresException>(error?.GetBaseException()).ConstraintName);
        }

        await AssertUnpublishedAsync();
        await ExecuteAsync("ALTER TABLE infrastructure.event_log DROP CONSTRAINT force_failure");
        await using var retry = OpenContext();
        (await retry.Attempts.SingleAsync()).Completed = true;
        var id = EventWriter.StageForPublication(retry, completion, context);
        await retry.SaveChangesAsync();

        await using var read = OpenContext();
        Assert.True((await read.Attempts.SingleAsync()).Completed);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM infrastructure.outbox"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM infrastructure.event_log"));
        var matches = await read.Database.SqlQuery<bool>($"""
            SELECT (to_jsonb(o) - 'dispatched_at') = to_jsonb(e)
                AND o.dispatched_at IS NULL AND e.message_id = {id}
                AND e.source_module = 'Execution' AND e.event_type = 'AttemptCompleted' AND e.event_version = 1
                AND e.project_id = {context.ProjectId} AND e.task_id = {context.TaskId}
                AND e.attempt_id = {context.AttemptId} AND e.correlation_id = {context.CorrelationId}
                AND e.causation_id = {context.CausationId}
                AND e.configuration_version_id = {context.ConfigurationVersionId}
                AND e.payload->>'candidateSha' = {completion.CandidateSha} AS "Value"
            FROM infrastructure.event_log e JOIN infrastructure.outbox o USING (message_id)
            """).SingleAsync();
        Assert.True(matches);
    }

    private async Task AssertUnpublishedAsync()
    {
        await using var read = OpenContext();
        Assert.False((await read.Attempts.SingleAsync()).Completed);
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM infrastructure.outbox"));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM infrastructure.event_log"));
    }

    [PostgresFact]
    public async Task Lost_acknowledgement_replays_neither_handler_and_preserves_history()
    {
        var id = await PublishAsync();
        await ExecuteAsync("ALTER TABLE infrastructure.outbox ADD CONSTRAINT lose_ack CHECK (dispatched_at IS NULL)");
        var error = await Assert.ThrowsAsync<PostgresException>(() => DispatchAsync());
        Assert.Equal("lose_ack", error.ConstraintName);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM infrastructure.outbox WHERE dispatched_at IS NULL"));
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM infrastructure.inbox"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM fixture.requests"));

        await ExecuteAsync("ALTER TABLE infrastructure.outbox DROP CONSTRAINT lose_ack");
        await DispatchAsync();
        await using var read = OpenContext();
        var handlers = await read.Database.SqlQuery<string>($"""
            SELECT handler_id FROM infrastructure.inbox
            WHERE message_id = {id} AND task_id = {context.TaskId} AND attempt_id = {context.AttemptId}
            ORDER BY handler_id
            """).ToListAsync();
        Assert.Equal(["observer", "workflow.verify"], handlers);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM fixture.requests"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM fixture.deliveries"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM infrastructure.event_log"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM infrastructure.outbox WHERE dispatched_at IS NOT NULL"));
    }

    [PostgresFact]
    public async Task Handler_failure_rolls_back_its_receipt_effect_and_follow_up_but_keeps_other_receipts()
    {
        static void Register(IServiceCollection services)
        {
            services.AddEventHandler<AttemptCompleted, TestDbContext, PublishFollowUp>("workflow.publish");
            services.AddEventHandler<AttemptCompleted, TestDbContext, RequestVerification>("workflow.verify");
        }
        var original = await PublishAsync();
        await ExecuteAsync("""
            ALTER TABLE infrastructure.event_log ADD CONSTRAINT fail_follow_up
            CHECK (event_type <> 'VerificationRequested')
            """);
        await DispatchAsync(Register);
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM fixture.deliveries"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM infrastructure.inbox"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM fixture.requests"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM infrastructure.event_log"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM infrastructure.outbox WHERE dispatched_at IS NULL"));

        await ExecuteAsync("ALTER TABLE infrastructure.event_log DROP CONSTRAINT fail_follow_up");
        await DispatchAsync(Register);
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM infrastructure.inbox"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM fixture.deliveries"));
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM infrastructure.event_log"));
        await using var read = OpenContext();
        Assert.True(await read.Database.SqlQuery<bool>($"""
            SELECT causation_id = {original} AND correlation_id = {context.CorrelationId} AS "Value"
            FROM infrastructure.outbox WHERE dispatched_at IS NULL AND event_type = 'VerificationRequested'
            """).SingleAsync());
    }

    [PostgresFact]
    public async Task Concurrent_polls_and_a_second_message_about_the_same_attempt_request_verification_once()
    {
        await PublishAsync();
        // Hold both insertions until PostgreSQL confirms both readers saw the same pending message.
        await using var gate = OpenContext();
        await using var transaction = await gate.Database.BeginTransactionAsync();
        await gate.Database.ExecuteSqlRawAsync("LOCK TABLE infrastructure.inbox IN SHARE MODE");
        var polls = Task.WhenAll(DispatchAsync(), DispatchAsync());
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            while (await CountAsync("""
                SELECT count(*) FROM pg_locks WHERE relation = 'infrastructure.inbox'::regclass
                AND database = (SELECT oid FROM pg_database WHERE datname = current_database())
                AND mode = 'RowExclusiveLock' AND NOT granted
                """) < 2)
                await Task.Delay(25, timeout.Token);
        }
        finally
        {
            await transaction.RollbackAsync();
            await polls;
        }
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM infrastructure.inbox"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM fixture.deliveries"));

        await PublishAsync();
        await DispatchAsync();
        Assert.Equal(4, await CountAsync("SELECT count(*) FROM infrastructure.inbox"));
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM fixture.deliveries"));
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM infrastructure.event_log"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM fixture.requests"));
    }

    [PostgresFact]
    public async Task Unhandled_versions_stay_pending_without_blocking_a_later_page()
    {
        await using var db = OpenContext();
        for (var i = 0; i < 50; i++)
            EventWriter.StageForPublication(db, new AttemptCompletedV2(completion.CandidateSha), context);
        await db.SaveChangesAsync();
        await PublishAsync();
        await DispatchAsync();
        Assert.Equal(50, await CountAsync("SELECT count(*) FROM infrastructure.outbox WHERE dispatched_at IS NULL"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM fixture.deliveries"));
    }

    [PostgresFact]
    public async Task History_rejects_modification()
    {
        await PublishAsync();
        foreach (var sql in new[]
        {
            "UPDATE infrastructure.event_log SET event_version = 2",
            "DELETE FROM infrastructure.event_log",
            "TRUNCATE infrastructure.event_log"
        })
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(sql));
            Assert.Equal("Event history is append-only", error.MessageText);
        }
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM infrastructure.event_log"));
    }
}
