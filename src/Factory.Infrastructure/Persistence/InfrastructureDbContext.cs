using Microsoft.EntityFrameworkCore;

namespace Factory.Infrastructure.Persistence;

internal sealed class InfrastructureDbContext(DbContextOptions<InfrastructureDbContext> options) : DbContext(options)
{
    internal const string Schema = "infrastructure";

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.MapSharedTablesForOwner();

        var route = modelBuilder.Entity<OutboxRoute>();
        route.ToTable("outbox_routes");
        route.HasKey(r => new { r.SourceModule, r.EventType, r.EventVersion, r.HandlerId });
        route.Property(r => r.SourceModule).HasColumnName("source_module");
        route.Property(r => r.EventType).HasColumnName("event_type");
        route.Property(r => r.EventVersion).HasColumnName("event_version");
        route.Property(r => r.HandlerId).HasColumnName("handler_id");

        var delivery = modelBuilder.Entity<OutboxDelivery>();
        delivery.ToTable("outbox_deliveries");
        delivery.HasKey(d => new { d.MessageId, d.HandlerId });
        delivery.Property(d => d.MessageId).HasColumnName("message_id");
        delivery.Property(d => d.HandlerId).HasColumnName("handler_id");
        delivery.Property(d => d.OccurredAt).HasColumnName("occurred_at");
        delivery.Property(d => d.DeliveredAt).HasColumnName("delivered_at");
        delivery.HasOne(d => d.Message).WithMany().HasForeignKey(d => d.MessageId).OnDelete(DeleteBehavior.Restrict);
        delivery.HasIndex(d => new { d.OccurredAt, d.MessageId, d.HandlerId })
            .HasDatabaseName("ix_outbox_deliveries_pending").HasFilter("delivered_at IS NULL");
    }
}
