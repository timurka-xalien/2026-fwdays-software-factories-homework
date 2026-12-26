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
        Assert.Equal(2, await CountAsync("""
            SELECT count(*) FROM infrastructure.outbox_deliveries WHERE delivered_at IS NULL
            """));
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
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM infrastructure.outbox_deliveries"));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM infrastructure.event_log"));
    }

    [PostgresFact]
    public async Task Idle_poll_only_reads_pending_deliveries_with_a_large_completed_history()
    {
        await ExecuteAsync("""
            INSERT INTO infrastructure.outbox
                (message_id, source_module, event_type, event_version, project_id, correlation_id,
                 occurred_at, payload, dispatched_at)
            SELECT gen_random_uuid(), 'Execution', 'AttemptCompleted', 1, gen_random_uuid(),
                   gen_random_uuid(), now(), '{}', now()
            FROM generate_series(1, 5000);
            UPDATE infrastructure.outbox_deliveries SET delivered_at = now();
            ANALYZE infrastructure.outbox_deliveries;
            """);
        Assert.Equal(10000, await CountAsync("SELECT count(*) FROM infrastructure.outbox_deliveries"));
        await using var db = OpenContext();
        var plan = await db.Database.SqlQueryRaw<string>("""
            EXPLAIN (ANALYZE, COSTS OFF)
            SELECT message_id, handler_id, occurred_at, delivered_at FROM infrastructure.outbox_deliveries
            WHERE delivered_at IS NULL ORDER BY occurred_at, message_id, handler_id LIMIT 50
            """).ToListAsync();
        Assert.Contains("ix_outbox_deliveries_pending", string.Join('\n', plan));

        // A dispatcher that checks receipts or loads old payloads would block behind these locks.
        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync("""
            LOCK TABLE infrastructure.outbox, infrastructure.inbox IN ACCESS EXCLUSIVE MODE
            """);
        await DispatchAsync().WaitAsync(TimeSpan.FromSeconds(10));
    }

    [PostgresFact]
    public async Task Changing_routes_only_changes_the_recipients_of_future_messages()
    {
        var first = await PublishAsync();
        await ExecuteAsync("""
            UPDATE infrastructure.outbox_routes SET handler_id = 'new.observer' WHERE handler_id = 'observer'
            """);
        var second = await PublishAsync();

        static void Register(IServiceCollection services)
        {
            services.AddEventHandler<AttemptCompleted, TestDbContext, RequestVerification>("workflow.verify");
            services.AddEventHandler<AttemptCompleted, TestDbContext, RecordDelivery>("observer");
            services.AddEventHandler<AttemptCompleted, TestDbContext, RecordDelivery>("new.observer");
        }
        await DispatchAsync(Register);
        await DispatchAsync(Register);

        await using var db = OpenContext();
        var observers = await db.Database.SqlQuery<Guid>($"""
            SELECT message_id AS "Value" FROM infrastructure.inbox
            WHERE handler_id IN ('observer', 'new.observer') ORDER BY handler_id DESC
            """).ToListAsync();
        Assert.Equal([first, second], observers);
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM fixture.deliveries"));
        Assert.Equal(4, await CountAsync("SELECT count(*) FROM infrastructure.outbox_deliveries WHERE delivered_at IS NOT NULL"));
    }

    [PostgresFact]
    public async Task A_new_controller_delivers_only_the_missing_handler_after_an_older_one_acknowledged()
    {
        await PublishAsync();
        await DispatchAsync(services =>
            services.AddEventHandler<AttemptCompleted, TestDbContext, RecordDelivery>("observer"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM infrastructure.outbox WHERE dispatched_at IS NULL"));
        Assert.Equal(1, await CountAsync("""
            SELECT count(*) FROM infrastructure.outbox_deliveries
            WHERE handler_id = 'workflow.verify' AND delivered_at IS NULL
            """));
        // Even a pre-migration binary updating the summary cannot close the second delivery.
        await ExecuteAsync("UPDATE infrastructure.outbox SET dispatched_at = now()");
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM infrastructure.inbox"));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM fixture.requests"));

        // The current controller also knows workflow.verify. Neither a restart nor a second poll
        // should be able to repeat the observer's non-idempotent insert.
        await DispatchAsync();
        await DispatchAsync();
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM fixture.requests"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM fixture.deliveries"));
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM infrastructure.inbox"));
        Assert.Equal(2, await CountAsync("""
            SELECT count(*) FROM infrastructure.outbox_deliveries WHERE delivered_at IS NOT NULL
            """));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM infrastructure.event_log"));
    }

    [PostgresFact]
    public async Task A_retired_receipt_does_not_hide_a_failed_delivery_to_the_current_handler()
    {
        await ExecuteAsync("""
            INSERT INTO infrastructure.outbox_routes VALUES ('Execution', 'AttemptCompleted', 1, 'retired')
            """);
        await PublishAsync();
        await DispatchAsync(services =>
        {
            services.AddEventHandler<AttemptCompleted, TestDbContext, RecordDelivery>("observer");
            services.AddEventHandler<AttemptCompleted, TestDbContext, RecordDelivery>("retired");
        });
        await ExecuteAsync("""
            DELETE FROM infrastructure.outbox_routes WHERE handler_id = 'retired';
            ALTER TABLE fixture.requests ADD CONSTRAINT fail_request CHECK (false);
            """);
        await DispatchAsync();
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM fixture.requests"));
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM infrastructure.inbox"));

        await ExecuteAsync("ALTER TABLE fixture.requests DROP CONSTRAINT fail_request");
        await Task.WhenAll(DispatchAsync(), DispatchAsync());
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM fixture.requests"));
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM fixture.deliveries"));
        Assert.Equal(3, await CountAsync("SELECT count(*) FROM infrastructure.inbox"));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM infrastructure.outbox_deliveries WHERE delivered_at IS NULL"));
    }

    [PostgresFact]
    public async Task A_failed_acknowledgement_does_not_block_the_next_handler_in_the_same_poll()
    {
        await PublishAsync();
        await ExecuteAsync("""
            ALTER TABLE infrastructure.outbox_deliveries ADD CONSTRAINT lose_first_ack
            CHECK (handler_id <> 'observer' OR delivered_at IS NULL)
            """);

        await DispatchAsync();
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM infrastructure.inbox"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM fixture.requests"));
        Assert.Equal(1, await CountAsync("""
            SELECT count(*) FROM infrastructure.outbox_deliveries
            WHERE handler_id = 'workflow.verify' AND delivered_at IS NOT NULL
            """));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM infrastructure.outbox WHERE dispatched_at IS NULL"));

        await ExecuteAsync("ALTER TABLE infrastructure.outbox_deliveries DROP CONSTRAINT lose_first_ack");
        await DispatchAsync();
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM fixture.deliveries"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM fixture.requests"));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM infrastructure.outbox_deliveries WHERE delivered_at IS NULL"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM infrastructure.outbox WHERE dispatched_at IS NOT NULL"));
    }

    [PostgresFact]
    public async Task Lost_acknowledgement_replays_neither_handler_and_preserves_history()
    {
        var id = await PublishAsync();
        await ExecuteAsync("ALTER TABLE infrastructure.outbox ADD CONSTRAINT lose_ack CHECK (dispatched_at IS NULL)");
        await DispatchAsync();
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM infrastructure.outbox_deliveries WHERE delivered_at IS NULL"));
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
        await ExecuteAsync("""
            UPDATE infrastructure.outbox_routes SET handler_id = 'workflow.publish' WHERE handler_id = 'observer'
            """);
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
    public async Task Unhandled_versions_stay_pending_when_a_page_splits_two_handlers_for_one_message()
    {
        await ExecuteAsync("""
            INSERT INTO infrastructure.outbox_routes VALUES ('Execution', 'AttemptCompleted', 2, 'observer')
            """);
        await using var db = OpenContext();
        for (var i = 0; i < 49; i++)
            EventWriter.StageForPublication(db, new AttemptCompletedV2(completion.CandidateSha), context);
        await db.SaveChangesAsync();
        await PublishAsync();
        await DispatchAsync();
        Assert.Equal(49, await CountAsync("SELECT count(*) FROM infrastructure.outbox WHERE dispatched_at IS NULL"));
        Assert.Equal(49, await CountAsync("SELECT count(*) FROM infrastructure.outbox_deliveries WHERE delivered_at IS NULL"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM fixture.deliveries"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM fixture.requests"));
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
