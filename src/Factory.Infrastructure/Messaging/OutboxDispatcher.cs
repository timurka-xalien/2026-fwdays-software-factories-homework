using Factory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Factory.Infrastructure.Messaging;

public interface IOutboxDispatcher
{
    Task DispatchPendingAsync(CancellationToken cancellationToken);
}

internal sealed class OutboxDispatcher(
    InfrastructureDbContext db,
    IServiceScopeFactory scopes,
    IEnumerable<ISubscription> subscriptions,
    ILogger<OutboxDispatcher> logger) : IOutboxDispatcher
{
    private readonly ILookup<EventContract, ISubscription> handlers = subscriptions.ToLookup(s => s.Contract);

    public async Task DispatchPendingAsync(CancellationToken cancellationToken)
    {
        const int pageSize = 50;
        var pending = db.Set<OutboxMessage>().AsNoTracking().Where(m => m.DispatchedAt == null);
        OutboxMessage? cursor = null;
        while (true)
        {
            // Advance past failed messages within this poll. The next poll starts at the oldest pending row.
            var page = cursor is null ? pending : pending.Where(m => EF.Functions.GreaterThan(
                ValueTuple.Create(m.OccurredAt, m.MessageId), ValueTuple.Create(cursor.OccurredAt, cursor.MessageId)));
            var messages = await page.OrderBy(m => m.OccurredAt).ThenBy(m => m.MessageId)
                .Take(pageSize).ToListAsync(cancellationToken);

            foreach (var message in messages)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await DispatchAsync(message, cancellationToken);
            }

            if (messages.Count < pageSize)
                return;
            cursor = messages[^1];
        }
    }

    private async Task DispatchAsync(OutboxMessage message, CancellationToken token)
    {
        var envelope = message.ToEnvelope();
        if (!handlers.Contains(envelope.Contract))
        {
            logger.LogWarning("No handler for {Contract}. Message {MessageId} remains pending.",
                envelope.Contract, message.MessageId);
            return;
        }

        var succeeded = true;
        foreach (var handler in handlers[envelope.Contract])
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await handler.DeliverAsync(scope.ServiceProvider, envelope, message.Payload, token);
            }
            catch (Exception error) when (!token.IsCancellationRequested)
            {
                succeeded = false;
                logger.LogError("Handler {HandlerId} failed for message {MessageId} ({ErrorType}). Will retry.",
                    handler.HandlerId, message.MessageId, error.GetType().Name);
            }
        }

        if (succeeded)
        {
            await db.Set<OutboxMessage>().Where(m => m.MessageId == message.MessageId && m.DispatchedAt == null)
                .ExecuteUpdateAsync(setters => setters.SetProperty(m => m.DispatchedAt, DateTimeOffset.UtcNow), token);
        }
    }
}
