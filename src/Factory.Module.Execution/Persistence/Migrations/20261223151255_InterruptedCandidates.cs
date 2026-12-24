using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Factory.Module.Execution.Persistence.Migrations
{
    /// <inheritdoc />
    internal partial class InterruptedCandidates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "recovered_sha",
                schema: "execution",
                table: "cli_runs",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "recovery",
                schema: "execution",
                table: "cli_runs",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "recovered_sha",
                schema: "execution",
                table: "cli_runs");

            migrationBuilder.DropColumn(
                name: "recovery",
                schema: "execution",
                table: "cli_runs");
        }
    }
}
