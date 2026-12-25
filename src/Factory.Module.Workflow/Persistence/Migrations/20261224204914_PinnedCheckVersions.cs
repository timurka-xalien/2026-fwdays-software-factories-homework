using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Factory.Module.Workflow.Persistence.Migrations
{
    /// <inheritdoc />
    internal partial class PinnedCheckVersions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "checker_version",
                schema: "workflow",
                table: "continuations",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "requirements_version",
                schema: "workflow",
                table: "continuations",
                type: "text",
                nullable: true);

            // Older pending requests did not record the intended check. Never infer it from today's default.
            migrationBuilder.Sql("""
                UPDATE workflow.tasks SET status = 'NeedsReview' WHERE status = 'AwaitingVerification';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "checker_version",
                schema: "workflow",
                table: "continuations");

            migrationBuilder.DropColumn(
                name: "requirements_version",
                schema: "workflow",
                table: "continuations");
        }
    }
}
