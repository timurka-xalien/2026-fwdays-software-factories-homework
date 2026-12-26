using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Factory.Module.Workflow.Persistence.Migrations
{
    /// <inheritdoc />
    internal partial class SetupTasks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "draft",
                schema: "workflow",
                table: "agent_tasks",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "comment",
                schema: "workflow",
                table: "agent_questions",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "check_evidence",
                schema: "workflow",
                table: "agent_attempts",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "draft",
                schema: "workflow",
                table: "agent_tasks");

            migrationBuilder.DropColumn(
                name: "comment",
                schema: "workflow",
                table: "agent_questions");

            migrationBuilder.DropColumn(
                name: "check_evidence",
                schema: "workflow",
                table: "agent_attempts");
        }
    }
}
