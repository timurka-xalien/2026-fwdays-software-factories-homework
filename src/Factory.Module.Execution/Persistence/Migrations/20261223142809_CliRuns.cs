using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Factory.Module.Execution.Persistence.Migrations
{
    /// <inheritdoc />
    internal partial class CliRuns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "cli_runs",
                schema: "execution",
                columns: table => new
                {
                    attempt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    repository_root = table.Column<string>(type: "text", nullable: false),
                    starting_sha = table.Column<string>(type: "text", nullable: false),
                    deadline = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    pid = table.Column<int>(type: "integer", nullable: true),
                    creation_file_time = table.Column<long>(type: "bigint", nullable: true),
                    image_path = table.Column<string>(type: "text", nullable: true),
                    byte_offset = table.Column<long>(type: "bigint", nullable: false),
                    records = table.Column<int>(type: "integer", nullable: false),
                    saw_success = table.Column<bool>(type: "boolean", nullable: false),
                    capture_gap = table.Column<bool>(type: "boolean", nullable: false),
                    exit_code = table.Column<int>(type: "integer", nullable: true),
                    state = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_cli_runs", x => x.attempt_id);
                    table.ForeignKey(
                        name: "FK_cli_runs_attempts_attempt_id",
                        column: x => x.attempt_id,
                        principalSchema: "execution",
                        principalTable: "attempts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "cli_runs",
                schema: "execution");
        }
    }
}
