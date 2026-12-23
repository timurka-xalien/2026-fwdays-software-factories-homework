using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Factory.Infrastructure.Messaging;

public interface IEventHandler<TEvent, TContext>
    where TEvent : IIntegrationEvent
    where TContext : DbContext
{
    Task HandleAsync(TContext db, TEvent message, EventEnvelope envelope, CancellationToken cancellationToken);
}

public static class EventHandling
{
    public static IServiceCollection AddEventHandler<TEvent, TContext, THandler>(
        this IServiceCollection services, string handlerId)
        where TEvent : IIntegrationEvent
        where TContext : DbContext
        where THandler : class, IEventHandler<TEvent, TContext>
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(handlerId);
        if (services.Any(s => s.ImplementationInstance is ISubscription existing &&
            existing.Contract == TEvent.Contract && existing.HandlerId == handlerId))
            throw new InvalidOperationException($"Duplicate handler '{handlerId}' for {TEvent.Contract}.");

        services.AddScoped<THandler>();
        return services.AddSingleton<ISubscription>(new Subscription<TEvent, TContext, THandler>(handlerId));
    }
}

internal interface ISubscription
{
    EventContract Contract { get; }
    string HandlerId { get; }
    Task DeliverAsync(IServiceProvider scope, EventEnvelope envelope, string payload, CancellationToken token);
}

internal sealed class Subscription<TEvent, TContext, THandler>(string handlerId) : ISubscription
    where TEvent : IIntegrationEvent
    where TContext : DbContext
    where THandler : class, IEventHandler<TEvent, TContext>
{
    public EventContract Contract => TEvent.Contract;
    public string HandlerId => handlerId;

    public async Task DeliverAsync(IServiceProvider scope, EventEnvelope envelope, string payload, CancellationToken token)
    {
        var db = scope.GetRequiredService<TContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var context = envelope.Context;
        var claimed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO infrastructure.inbox (message_id, handler_id, task_id, attempt_id, processed_at)
            VALUES ({envelope.MessageId}, {HandlerId}, {context.TaskId}, {context.AttemptId}, {DateTimeOffset.UtcNow})
            ON CONFLICT (message_id, handler_id) DO NOTHING
            """, token);
        if (claimed == 0)
            return;

        var message = JsonSerializer.Deserialize<TEvent>(payload, JsonSerializerOptions.Web)
            ?? throw new JsonException("Missing event payload.");
        var handler = scope.GetRequiredService<THandler>();
        await handler.HandleAsync(db, message, envelope, token);
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
    }
}
