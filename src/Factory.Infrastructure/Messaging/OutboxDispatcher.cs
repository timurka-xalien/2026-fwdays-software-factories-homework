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
    private readonly Dictionary<(EventContract, string), ISubscription> handlers =
        subscriptions.ToDictionary(s => (s.Contract, s.HandlerId));

    public async Task DispatchPendingAsync(CancellationToken cancellationToken)
    {
        const int pageSize = 50;
        var pending = db.Set<OutboxDelivery>().AsNoTracking().Where(d => d.DeliveredAt == null);
        OutboxDelivery? cursor = null;
        while (true)
        {
            // A page can end between two handlers of the same event. Skip failures until the next poll.
            var page = cursor is null ? pending : pending.Where(d => EF.Functions.GreaterThan(
                ValueTuple.Create(d.OccurredAt, d.MessageId, d.HandlerId),
                ValueTuple.Create(cursor.OccurredAt, cursor.MessageId, cursor.HandlerId)));
            var deliveries = await page.OrderBy(d => d.OccurredAt).ThenBy(d => d.MessageId).ThenBy(d => d.HandlerId)
                .Take(pageSize).ToListAsync(cancellationToken);
            if (deliveries.Count == 0)
                return;

            // Idle polls never read the payloads. Fetch each message only once per page.
            var ids = deliveries.Select(d => d.MessageId).Distinct().ToArray();
            var messages = await db.Set<OutboxMessage>().AsNoTracking().Where(m => ids.Contains(m.MessageId))
                .ToDictionaryAsync(m => m.MessageId, cancellationToken);
            foreach (var delivery in deliveries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await DispatchAsync(messages[delivery.MessageId], delivery.HandlerId, cancellationToken);
            }

            if (deliveries.Count < pageSize)
                return;
            cursor = deliveries[^1];
        }
    }

    private async Task DispatchAsync(OutboxMessage message, string handlerId, CancellationToken token)
    {
        var envelope = message.ToEnvelope();
        if (!handlers.TryGetValue((envelope.Contract, handlerId), out var handler))
        {
            logger.LogWarning("No handler {HandlerId} for {Contract}. Message {MessageId} remains pending.",
                handlerId, envelope.Contract, message.MessageId);
            return;
        }

        var operation = "Delivery";
        try
        {
            await using (var scope = scopes.CreateAsyncScope())
                await handler.DeliverAsync(scope.ServiceProvider, envelope, message.Payload, token);

            operation = "Acknowledgement";
            await AcknowledgeAsync(message.MessageId, handlerId, token);
        }
        catch (Exception error) when (!token.IsCancellationRequested)
        {
            logger.LogError("{Operation} failed for handler {HandlerId}, message {MessageId} ({ErrorType}). Will retry.",
                operation, handlerId, message.MessageId, error.GetType().Name);
        }
    }

    private async Task AcknowledgeAsync(Guid messageId, string handlerId, CancellationToken token)
    {
        // Serialize only the short acknowledgements for this message. The last one updates the
        // legacy summary. Losing an acknowledgement is safe because the inbox has already committed.
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT 1 FROM infrastructure.outbox WHERE message_id = {messageId} FOR UPDATE;

            UPDATE infrastructure.outbox_deliveries SET delivered_at = now()
            WHERE message_id = {messageId} AND handler_id = {handlerId} AND delivered_at IS NULL;

            UPDATE infrastructure.outbox SET dispatched_at = now()
            WHERE message_id = {messageId} AND dispatched_at IS NULL AND NOT EXISTS (
                SELECT 1 FROM infrastructure.outbox_deliveries
                WHERE message_id = {messageId} AND delivered_at IS NULL);
            """, token);
        await transaction.CommitAsync(token);
    }
}
