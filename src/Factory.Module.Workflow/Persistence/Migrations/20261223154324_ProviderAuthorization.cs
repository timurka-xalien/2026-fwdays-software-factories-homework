using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Factory.Module.Workflow.Persistence.Migrations
{
    /// <inheritdoc />
    internal partial class ProviderAuthorization : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_questions_task_id_after_attempt",
                schema: "workflow",
                table: "questions");

            migrationBuilder.DropCheckConstraint(
                name: "known_answer",
                schema: "workflow",
                table: "human_decisions");

            migrationBuilder.AddColumn<string>(
                name: "kind",
                schema: "workflow",
                table: "questions",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "sequence",
                schema: "workflow",
                table: "questions",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            // Older tasks have at most one question per attempt. Rechecks can ask several before one launch.
            migrationBuilder.Sql("""
                WITH ordered AS (
                    SELECT id, row_number() OVER (PARTITION BY task_id ORDER BY after_attempt) - 1 AS position
                    FROM workflow.questions
                )
                UPDATE workflow.questions q SET sequence = ordered.position,
                    kind = CASE
                        WHEN q.after_attempt = 0 THEN 'Start'
                        WHEN EXISTS (
                            SELECT FROM workflow.continuations c WHERE c.task_id = q.task_id
                              AND c.number = q.after_attempt AND c.reaction = 'ReviewInterruption'
                        ) THEN 'Recovery'
                        ELSE 'Quota'
                    END
                FROM ordered WHERE q.id = ordered.id;
                ALTER TABLE workflow.questions ALTER COLUMN sequence DROP DEFAULT, ALTER COLUMN kind DROP DEFAULT;
                """);

            migrationBuilder.CreateTable(
                name: "authorization_checks",
                schema: "workflow",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    attempt_id = table.Column<Guid>(type: "uuid", nullable: true),
                    configuration_version_id = table.Column<Guid>(type: "uuid", nullable: true),
                    subscription = table.Column<string>(type: "text", nullable: false),
                    stage = table.Column<string>(type: "text", nullable: false),
                    result = table.Column<string>(type: "text", nullable: false),
                    checked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "clock_timestamp()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_authorization_checks", x => x.id);
                    table.ForeignKey(
                        name: "FK_authorization_checks_continuations_request_id",
                        column: x => x.request_id,
                        principalSchema: "workflow",
                        principalTable: "continuations",
                        principalColumn: "request_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_questions_task_id_sequence",
                schema: "workflow",
                table: "questions",
                columns: new[] { "task_id", "sequence" },
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "known_answer",
                schema: "workflow",
                table: "human_decisions",
                sql: "answer IN ('Continue', 'Cancel', 'WaitForReset', 'SwitchProvider', 'Stop', 'Recheck')");

            migrationBuilder.CreateIndex(
                name: "IX_authorization_checks_request_id",
                schema: "workflow",
                table: "authorization_checks",
                column: "request_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (SELECT FROM workflow.authorization_checks) THEN
                        RAISE EXCEPTION 'Cannot remove recorded authorization history';
                    END IF;
                END $$;
                """);

            migrationBuilder.DropTable(
                name: "authorization_checks",
                schema: "workflow");

            migrationBuilder.DropIndex(
                name: "IX_questions_task_id_sequence",
                schema: "workflow",
                table: "questions");

            migrationBuilder.DropCheckConstraint(
                name: "known_answer",
                schema: "workflow",
                table: "human_decisions");

            migrationBuilder.DropColumn(
                name: "kind",
                schema: "workflow",
                table: "questions");

            migrationBuilder.DropColumn(
                name: "sequence",
                schema: "workflow",
                table: "questions");

            migrationBuilder.CreateIndex(
                name: "IX_questions_task_id_after_attempt",
                schema: "workflow",
                table: "questions",
                columns: new[] { "task_id", "after_attempt" },
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "known_answer",
                schema: "workflow",
                table: "human_decisions",
                sql: "answer IN ('Continue', 'Cancel', 'WaitForReset', 'SwitchProvider', 'Stop')");
        }
    }
}
