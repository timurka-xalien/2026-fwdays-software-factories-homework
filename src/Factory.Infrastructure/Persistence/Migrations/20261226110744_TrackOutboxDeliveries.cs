using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Factory.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    internal partial class TrackOutboxDeliveries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "outbox_deliveries",
                schema: "infrastructure",
                columns: table => new
                {
                    message_id = table.Column<Guid>(type: "uuid", nullable: false),
                    handler_id = table.Column<string>(type: "text", nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    delivered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_outbox_deliveries", x => new { x.message_id, x.handler_id });
                    table.ForeignKey(
                        name: "FK_outbox_deliveries_outbox_message_id",
                        column: x => x.message_id,
                        principalSchema: "infrastructure",
                        principalTable: "outbox",
                        principalColumn: "message_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "outbox_routes",
                schema: "infrastructure",
                columns: table => new
                {
                    source_module = table.Column<string>(type: "text", nullable: false),
                    event_type = table.Column<string>(type: "text", nullable: false),
                    event_version = table.Column<int>(type: "integer", nullable: false),
                    handler_id = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_outbox_routes", x => new { x.source_module, x.event_type, x.event_version, x.handler_id });
                });

            // Snapshot the routes for every writer, including CLI commands and older controllers.
            // CREATE TRIGGER also excludes concurrent outbox inserts until the backfill commits.
            migrationBuilder.Sql("""
                INSERT INTO infrastructure.outbox_routes (source_module, event_type, event_version, handler_id)
                VALUES ('Execution', 'AttemptReported', 1, 'workflow.attempt-reported'),
                       ('Execution', 'AgentRunEnded', 1, 'workflow.task-run-ended'),
                       ('Verification', 'CandidateChecked', 1, 'workflow.candidate-checked'),
                       ('Verification', 'CandidateChecked', 1, 'workflow.task-checked');

                CREATE FUNCTION infrastructure.enqueue_deliveries() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    INSERT INTO infrastructure.outbox_deliveries (message_id, handler_id, occurred_at)
                    SELECT NEW.message_id, r.handler_id, NEW.occurred_at
                    FROM infrastructure.outbox_routes r
                    WHERE r.source_module = NEW.source_module AND r.event_type = NEW.event_type
                      AND r.event_version = NEW.event_version;
                    IF NOT FOUND THEN
                        RAISE WARNING 'No route for outbox message %', NEW.message_id;
                    END IF;
                    RETURN NEW;
                END;
                $$;

                CREATE TRIGGER enqueue_deliveries AFTER INSERT ON infrastructure.outbox
                FOR EACH ROW EXECUTE FUNCTION infrastructure.enqueue_deliveries();

                -- A legacy acknowledgement can cover only a subset of the expected handlers.
                INSERT INTO infrastructure.outbox_deliveries (message_id, handler_id, occurred_at, delivered_at)
                SELECT o.message_id, r.handler_id, o.occurred_at, i.processed_at
                FROM infrastructure.outbox o
                JOIN infrastructure.outbox_routes r USING (source_module, event_type, event_version)
                LEFT JOIN infrastructure.inbox i ON i.message_id = o.message_id AND i.handler_id = r.handler_id;

                -- A crash may have left all receipts committed and the old acknowledgement missing.
                UPDATE infrastructure.outbox o SET dispatched_at = done.last_receipt
                FROM (
                    SELECT message_id, max(delivered_at) AS last_receipt
                    FROM infrastructure.outbox_deliveries GROUP BY message_id
                    HAVING bool_and(delivered_at IS NOT NULL)
                ) done
                WHERE o.message_id = done.message_id AND o.dispatched_at IS NULL;
                """);

            migrationBuilder.CreateIndex(
                name: "ix_outbox_deliveries_pending",
                schema: "infrastructure",
                table: "outbox_deliveries",
                columns: new[] { "occurred_at", "message_id", "handler_id" },
                filter: "delivered_at IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER enqueue_deliveries ON infrastructure.outbox;
                DROP FUNCTION infrastructure.enqueue_deliveries();
                UPDATE infrastructure.outbox SET dispatched_at = NULL
                WHERE message_id IN (
                    SELECT message_id FROM infrastructure.outbox_deliveries WHERE delivered_at IS NULL);
                """);

            migrationBuilder.DropTable(
                name: "outbox_deliveries",
                schema: "infrastructure");

            migrationBuilder.DropTable(
                name: "outbox_routes",
                schema: "infrastructure");
        }
    }
}
