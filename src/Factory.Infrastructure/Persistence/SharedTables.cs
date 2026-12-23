using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Factory.Infrastructure.Persistence;

public static class SharedTables
{
    public static void MapSharedTablesForModule(this ModelBuilder modelBuilder)
        => MapSharedTables(modelBuilder, excludeFromMigrations: true);

    internal static void MapSharedTablesForOwner(this ModelBuilder modelBuilder)
        => MapSharedTables(modelBuilder, excludeFromMigrations: false);

    private static void MapSharedTables(ModelBuilder modelBuilder, bool excludeFromMigrations)
    {
        const string schema = InfrastructureDbContext.Schema;

        var inbox = modelBuilder.Entity<InboxReceipt>();
        inbox.ToTable("inbox", schema, table => table.ExcludeFromMigrations(excludeFromMigrations));
        inbox.HasKey(x => new { x.MessageId, x.HandlerId });
        inbox.Property(x => x.MessageId).HasColumnName("message_id");
        inbox.Property(x => x.HandlerId).HasColumnName("handler_id");
        inbox.Property(x => x.TaskId).HasColumnName("task_id");
        inbox.Property(x => x.AttemptId).HasColumnName("attempt_id");
        inbox.Property(x => x.ProcessedAt).HasColumnName("processed_at");

        var outbox = modelBuilder.Entity<OutboxMessage>();
        outbox.ToTable("outbox", schema, table => table.ExcludeFromMigrations(excludeFromMigrations));
        MapEnvelope(outbox);
        outbox.Property(x => x.DispatchedAt).HasColumnName("dispatched_at");
        outbox.HasIndex(x => x.OccurredAt).HasFilter("dispatched_at IS NULL");

        var history = modelBuilder.Entity<EventLogEntry>();
        history.ToTable("event_log", schema, table => table.ExcludeFromMigrations(excludeFromMigrations));
        MapEnvelope(history);
        history.HasIndex(x => new { x.TaskId, x.OccurredAt });
    }

    private static void MapEnvelope<T>(EntityTypeBuilder<T> entity) where T : StoredEvent
    {
        entity.HasKey(x => x.MessageId);
        entity.Property(x => x.MessageId).HasColumnName("message_id").ValueGeneratedNever();
        entity.Property(x => x.EventType).HasColumnName("event_type");
        entity.Property(x => x.EventVersion).HasColumnName("event_version");
        entity.Property(x => x.ProjectId).HasColumnName("project_id");
        entity.Property(x => x.TaskId).HasColumnName("task_id");
        entity.Property(x => x.AttemptId).HasColumnName("attempt_id");
        entity.Property(x => x.CorrelationId).HasColumnName("correlation_id");
        entity.Property(x => x.CausationId).HasColumnName("causation_id");
        entity.Property(x => x.ConfigurationVersionId).HasColumnName("configuration_version_id");
        entity.Property(x => x.OccurredAt).HasColumnName("occurred_at");
        entity.Property(x => x.SourceModule).HasColumnName("source_module");
        entity.Property(x => x.Payload).HasColumnName("payload").HasColumnType("jsonb");
    }
}
