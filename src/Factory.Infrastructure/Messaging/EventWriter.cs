using System.Text.Json;
using Factory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Factory.Infrastructure.Messaging;

public static class EventWriter
{
    public static Guid StageForPublication<TEvent>(DbContext db, TEvent message, EventContext context)
        where TEvent : IIntegrationEvent
    {
        ArgumentNullException.ThrowIfNull(message);
        var envelope = EventEnvelope.Create(TEvent.Contract, context);
        var payload = JsonSerializer.Serialize(message, JsonSerializerOptions.Web);

        db.Add(new OutboxMessage(envelope, payload));
        db.Add(new EventLogEntry(envelope, payload));
        return envelope.MessageId;
    }
}
