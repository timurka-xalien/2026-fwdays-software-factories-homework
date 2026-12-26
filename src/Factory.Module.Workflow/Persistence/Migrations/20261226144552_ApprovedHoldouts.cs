using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Factory.Module.Workflow.Persistence.Migrations
{
    /// <inheritdoc />
    internal partial class ApprovedHoldouts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "holdout_task_id",
                schema: "workflow",
                table: "agent_tasks",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "holdout_version",
                schema: "workflow",
                table: "agent_tasks",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "holdout_task_id",
                schema: "workflow",
                table: "agent_tasks");

            migrationBuilder.DropColumn(
                name: "holdout_version",
                schema: "workflow",
                table: "agent_tasks");
        }
    }
}
