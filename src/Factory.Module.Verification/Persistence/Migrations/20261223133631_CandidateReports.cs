using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Factory.Module.Verification.Persistence.Migrations
{
    /// <inheritdoc />
    internal partial class CandidateReports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "verification");

            migrationBuilder.CreateTable(
                name: "reports",
                schema: "verification",
                columns: table => new
                {
                    attempt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    task_id = table.Column<Guid>(type: "uuid", nullable: false),
                    configuration_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    candidate_sha = table.Column<string>(type: "text", nullable: false),
                    requirements_version = table.Column<string>(type: "text", nullable: false),
                    checker_version = table.Column<string>(type: "text", nullable: false),
                    verdict = table.Column<string>(type: "text", nullable: false),
                    reason = table.Column<string>(type: "text", nullable: false),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    evidence_path = table.Column<string>(type: "text", nullable: false),
                    evidence_sha256 = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_reports", x => x.attempt_id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_reports_task_id",
                schema: "verification",
                table: "reports",
                column: "task_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "reports",
                schema: "verification");
        }
    }
}
