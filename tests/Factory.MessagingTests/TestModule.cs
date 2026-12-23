using Factory.Infrastructure.Messaging;
using Factory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Factory.MessagingTests;

internal sealed class TestDbContext(DbContextOptions<TestDbContext> options) : DbContext(options)
{
    internal DbSet<Attempt> Attempts => Set<Attempt>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        builder.MapSharedTablesForModule();
        builder.Entity<Attempt>().ToTable("attempts", "fixture");
    }
}

internal sealed class Attempt
{
    public Guid Id { get; set; }
    public bool Completed { get; set; }
}

internal sealed record AttemptCompleted(string CandidateSha) : IIntegrationEvent
{
    public static EventContract Contract { get; } = new("Execution", "AttemptCompleted", 1);
}

internal sealed record AttemptCompletedV2(string CandidateSha) : IIntegrationEvent
{
    public static EventContract Contract { get; } = new("Execution", "AttemptCompleted", 2);
}

internal sealed record VerificationRequested(Guid AttemptId) : IIntegrationEvent
{
    public static EventContract Contract { get; } = new("Workflow", "VerificationRequested", 1);
}

internal sealed class RequestVerification : IEventHandler<AttemptCompleted, TestDbContext>
{
    public async Task HandleAsync(TestDbContext db, AttemptCompleted message, EventEnvelope envelope, CancellationToken token)
    {
        // Different messages about the same completion must still yield one automatic request.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO fixture.requests VALUES ({envelope.Context.AttemptId}, {message.CandidateSha})
            ON CONFLICT (attempt_id) DO NOTHING
            """, token);
    }
}

internal sealed class RecordDelivery : IEventHandler<AttemptCompleted, TestDbContext>
{
    public async Task HandleAsync(TestDbContext db, AttemptCompleted message, EventEnvelope envelope, CancellationToken token)
    {
        // Deliberately no unique constraint. A second invocation would leave a second row.
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO fixture.deliveries VALUES ({envelope.MessageId})", token);
    }
}

internal sealed class PublishFollowUp : IEventHandler<AttemptCompleted, TestDbContext>
{
    public async Task HandleAsync(TestDbContext db, AttemptCompleted message, EventEnvelope envelope, CancellationToken token)
    {
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO fixture.deliveries VALUES ({envelope.MessageId})", token);
        var context = envelope.Context with { CausationId = envelope.MessageId };
        EventWriter.StageForPublication(db, new VerificationRequested(context.AttemptId!.Value), context);
    }
}
