using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Factory.Module.Execution.Persistence.Migrations
{
    /// <inheritdoc />
    internal partial class MockAttempts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "execution");

            migrationBuilder.CreateTable(
                name: "attempts",
                schema: "execution",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    task_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<int>(type: "integer", nullable: false),
                    subscription = table.Column<string>(type: "text", nullable: false),
                    configuration_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    registered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "statement_timestamp()"),
                    outcome = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_attempts", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_attempts_request_id",
                schema: "execution",
                table: "attempts",
                column: "request_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_attempts_task_id_number",
                schema: "execution",
                table: "attempts",
                columns: new[] { "task_id", "number" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "attempts",
                schema: "execution");
        }
    }
}
