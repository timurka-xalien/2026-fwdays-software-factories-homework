using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Factory.Module.Execution.Persistence.Migrations
{
    /// <inheritdoc />
    internal partial class AgentRuns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "agent_runs",
                schema: "execution",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    configuration_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    agent = table.Column<string>(type: "text", nullable: false),
                    billing = table.Column<string>(type: "text", nullable: false),
                    time_limit = table.Column<TimeSpan>(type: "interval", nullable: false),
                    task = table.Column<string>(type: "text", nullable: false),
                    repository = table.Column<string>(type: "text", nullable: false),
                    @base = table.Column<string>(name: "base", type: "text", nullable: false),
                    data_directory = table.Column<string>(type: "text", nullable: false),
                    state = table.Column<string>(type: "text", nullable: false),
                    model = table.Column<string>(type: "text", nullable: true),
                    starting_sha = table.Column<string>(type: "text", nullable: true),
                    baseline = table.Column<string[]>(type: "text[]", nullable: false),
                    deadline = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    pid = table.Column<int>(type: "integer", nullable: true),
                    process_started = table.Column<long>(type: "bigint", nullable: true),
                    process_scope = table.Column<string>(type: "text", nullable: true),
                    stop_requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ending = table.Column<string>(type: "text", nullable: true),
                    output_offset = table.Column<long>(type: "bigint", nullable: false),
                    session_id = table.Column<string>(type: "text", nullable: true),
                    extensions = table.Column<string[]>(type: "text[]", nullable: false),
                    succeeded = table.Column<bool>(type: "boolean", nullable: true),
                    message = table.Column<string>(type: "text", nullable: true),
                    cost_usd = table.Column<decimal>(type: "numeric", nullable: true),
                    input_tokens = table.Column<long>(type: "bigint", nullable: true),
                    output_tokens = table.Column<long>(type: "bigint", nullable: true),
                    turns = table.Column<int>(type: "integer", nullable: true),
                    exit_code = table.Column<int>(type: "integer", nullable: true),
                    commit_sha = table.Column<string>(type: "text", nullable: true),
                    problems = table.Column<string[]>(type: "text[]", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_agent_runs", x => x.id);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "agent_runs",
                schema: "execution");
        }
    }
}
