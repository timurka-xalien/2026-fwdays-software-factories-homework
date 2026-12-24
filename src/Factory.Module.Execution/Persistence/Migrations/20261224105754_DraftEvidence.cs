using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Factory.Module.Execution.Persistence.Migrations
{
    /// <inheritdoc />
    internal partial class DraftEvidence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "draft",
                schema: "execution",
                table: "cli_runs",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "draft_number",
                schema: "execution",
                table: "cli_runs",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "starting_draft_number",
                schema: "execution",
                table: "cli_runs",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "draft",
                schema: "execution",
                table: "cli_runs");

            migrationBuilder.DropColumn(
                name: "draft_number",
                schema: "execution",
                table: "cli_runs");

            migrationBuilder.DropColumn(
                name: "starting_draft_number",
                schema: "execution",
                table: "cli_runs");
        }
    }
}
