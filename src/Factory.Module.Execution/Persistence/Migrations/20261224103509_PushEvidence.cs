using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Factory.Module.Execution.Persistence.Migrations
{
    /// <inheritdoc />
    internal partial class PushEvidence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "publication",
                schema: "execution",
                table: "cli_runs",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "remote_observed_sha",
                schema: "execution",
                table: "cli_runs",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "remote_starting_sha",
                schema: "execution",
                table: "cli_runs",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "publication",
                schema: "execution",
                table: "cli_runs");

            migrationBuilder.DropColumn(
                name: "remote_observed_sha",
                schema: "execution",
                table: "cli_runs");

            migrationBuilder.DropColumn(
                name: "remote_starting_sha",
                schema: "execution",
                table: "cli_runs");
        }
    }
}
