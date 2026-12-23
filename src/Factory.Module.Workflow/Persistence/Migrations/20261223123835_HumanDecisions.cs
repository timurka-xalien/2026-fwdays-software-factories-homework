using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Factory.Module.Workflow.Persistence.Migrations
{
    /// <inheritdoc />
    internal partial class HumanDecisions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "workflow");

            migrationBuilder.CreateTable(
                name: "tasks",
                schema: "workflow",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    start_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "statement_timestamp()"),
                    question_id = table.Column<Guid>(type: "uuid", nullable: false),
                    question = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tasks", x => x.id);
                    table.UniqueConstraint("AK_tasks_question_id", x => x.question_id);
                });

            migrationBuilder.CreateTable(
                name: "human_decisions",
                schema: "workflow",
                columns: table => new
                {
                    question_id = table.Column<Guid>(type: "uuid", nullable: false),
                    answer = table.Column<string>(type: "text", nullable: false),
                    configuration_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    answered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "statement_timestamp()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_human_decisions", x => x.question_id);
                    table.CheckConstraint("known_answer", "answer IN ('Continue', 'Cancel')");
                    table.ForeignKey(
                        name: "FK_human_decisions_tasks_question_id",
                        column: x => x.question_id,
                        principalSchema: "workflow",
                        principalTable: "tasks",
                        principalColumn: "question_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "continuations",
                schema: "workflow",
                columns: table => new
                {
                    question_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_continuations", x => x.question_id);
                    table.ForeignKey(
                        name: "FK_continuations_human_decisions_question_id",
                        column: x => x.question_id,
                        principalSchema: "workflow",
                        principalTable: "human_decisions",
                        principalColumn: "question_id",
                        onDelete: ReferentialAction.Restrict);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "continuations",
                schema: "workflow");

            migrationBuilder.DropTable(
                name: "human_decisions",
                schema: "workflow");

            migrationBuilder.DropTable(
                name: "tasks",
                schema: "workflow");
        }
    }
}
