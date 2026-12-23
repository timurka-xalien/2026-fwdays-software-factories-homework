using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Factory.Module.Workflow.Persistence.Migrations
{
    /// <inheritdoc />
    internal partial class QuotaCheckpoints : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_continuations_human_decisions_question_id",
                schema: "workflow",
                table: "continuations");

            migrationBuilder.DropForeignKey(
                name: "FK_human_decisions_tasks_question_id",
                schema: "workflow",
                table: "human_decisions");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_tasks_question_id",
                schema: "workflow",
                table: "tasks");

            migrationBuilder.DropCheckConstraint(
                name: "known_answer",
                schema: "workflow",
                table: "human_decisions");

            migrationBuilder.Sql("""
                ALTER TABLE workflow.tasks ADD COLUMN status text NOT NULL DEFAULT 'WaitingForHuman';
                UPDATE workflow.tasks t SET status = CASE d.answer WHEN 'Continue' THEN 'Ready' ELSE 'Cancelled' END
                FROM workflow.human_decisions d WHERE t.question_id = d.question_id;
                ALTER TABLE workflow.tasks ALTER COLUMN status DROP DEFAULT;

                ALTER TABLE workflow.continuations RENAME COLUMN question_id TO request_id;
                ALTER TABLE workflow.continuations ADD COLUMN task_id uuid;
                UPDATE workflow.continuations c SET task_id = t.id
                FROM workflow.tasks t WHERE t.question_id = c.request_id;
                ALTER TABLE workflow.continuations ALTER COLUMN task_id SET NOT NULL;
                """);
            migrationBuilder.AddColumn<Guid>(
                name: "attempt_id",
                schema: "workflow",
                table: "continuations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "denied_because",
                schema: "workflow",
                table: "continuations",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "dispatch_version_id",
                schema: "workflow",
                table: "continuations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "number",
                schema: "workflow",
                table: "continuations",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<string>(
                name: "reaction",
                schema: "workflow",
                table: "continuations",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "reaction_version_id",
                schema: "workflow",
                table: "continuations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "reset_version_id",
                schema: "workflow",
                table: "continuations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "subscription",
                schema: "workflow",
                table: "continuations",
                type: "text",
                nullable: false,
                defaultValue: "Primary");

            migrationBuilder.CreateTable(
                name: "questions",
                schema: "workflow",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    task_id = table.Column<Guid>(type: "uuid", nullable: false),
                    after_attempt = table.Column<int>(type: "integer", nullable: false),
                    prompt = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_questions", x => x.id);
                    table.ForeignKey(
                        name: "FK_questions_tasks_task_id",
                        column: x => x.task_id,
                        principalSchema: "workflow",
                        principalTable: "tasks",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.Sql("""
                INSERT INTO workflow.questions (id, task_id, after_attempt, prompt)
                SELECT question_id, id, 0, question FROM workflow.tasks;
                ALTER TABLE workflow.tasks DROP COLUMN question_id, DROP COLUMN question;
                ALTER TABLE workflow.continuations ALTER COLUMN number DROP DEFAULT, ALTER COLUMN subscription DROP DEFAULT;
                """);

            migrationBuilder.AddCheckConstraint(
                name: "known_answer",
                schema: "workflow",
                table: "human_decisions",
                sql: "answer IN ('Continue', 'Cancel', 'WaitForReset', 'SwitchProvider', 'Stop')");

            migrationBuilder.CreateIndex(
                name: "IX_continuations_attempt_id",
                schema: "workflow",
                table: "continuations",
                column: "attempt_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_continuations_task_id_number",
                schema: "workflow",
                table: "continuations",
                columns: new[] { "task_id", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_questions_task_id_after_attempt",
                schema: "workflow",
                table: "questions",
                columns: new[] { "task_id", "after_attempt" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_continuations_tasks_task_id",
                schema: "workflow",
                table: "continuations",
                column: "task_id",
                principalSchema: "workflow",
                principalTable: "tasks",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_human_decisions_questions_question_id",
                schema: "workflow",
                table: "human_decisions",
                column: "question_id",
                principalSchema: "workflow",
                principalTable: "questions",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_continuations_tasks_task_id",
                schema: "workflow",
                table: "continuations");

            migrationBuilder.DropForeignKey(
                name: "FK_human_decisions_questions_question_id",
                schema: "workflow",
                table: "human_decisions");

            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (SELECT FROM workflow.continuations WHERE attempt_id IS NOT NULL OR denied_because IS NOT NULL)
                       OR EXISTS (SELECT FROM workflow.questions WHERE after_attempt > 0) THEN
                        RAISE EXCEPTION 'Cannot remove recorded execution history';
                    END IF;
                END $$;
                ALTER TABLE workflow.tasks ADD COLUMN question_id uuid, ADD COLUMN question text;
                UPDATE workflow.tasks t SET question_id = q.id, question = q.prompt
                FROM workflow.questions q WHERE q.task_id = t.id AND q.after_attempt = 0;
                ALTER TABLE workflow.tasks ALTER COLUMN question_id SET NOT NULL,
                    ALTER COLUMN question SET NOT NULL, DROP COLUMN status;
                ALTER TABLE workflow.continuations RENAME COLUMN request_id TO question_id;
                ALTER TABLE workflow.continuations DROP COLUMN task_id, DROP COLUMN number, DROP COLUMN subscription,
                    DROP COLUMN attempt_id, DROP COLUMN dispatch_version_id, DROP COLUMN denied_because,
                    DROP COLUMN reaction, DROP COLUMN reaction_version_id, DROP COLUMN reset_version_id;
                DROP TABLE workflow.questions;
                ALTER TABLE workflow.human_decisions DROP CONSTRAINT known_answer;
                """);
            migrationBuilder.AddUniqueConstraint(
                name: "AK_tasks_question_id",
                schema: "workflow",
                table: "tasks",
                column: "question_id");

            migrationBuilder.AddCheckConstraint(
                name: "known_answer",
                schema: "workflow",
                table: "human_decisions",
                sql: "answer IN ('Continue', 'Cancel')");

            migrationBuilder.AddForeignKey(
                name: "FK_continuations_human_decisions_question_id",
                schema: "workflow",
                table: "continuations",
                column: "question_id",
                principalSchema: "workflow",
                principalTable: "human_decisions",
                principalColumn: "question_id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_human_decisions_tasks_question_id",
                schema: "workflow",
                table: "human_decisions",
                column: "question_id",
                principalSchema: "workflow",
                principalTable: "tasks",
                principalColumn: "question_id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}
