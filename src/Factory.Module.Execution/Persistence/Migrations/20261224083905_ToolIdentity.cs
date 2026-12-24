using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Factory.Module.Execution.Persistence.Migrations
{
    /// <inheritdoc />
    internal partial class ToolIdentity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "tool_creation_file_time",
                schema: "execution",
                table: "cli_runs",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "tool_pid",
                schema: "execution",
                table: "cli_runs",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "tool_creation_file_time",
                schema: "execution",
                table: "cli_runs");

            migrationBuilder.DropColumn(
                name: "tool_pid",
                schema: "execution",
                table: "cli_runs");
        }
    }
}
