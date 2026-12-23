using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Factory.Module.Workflow.Persistence.Migrations
{
    /// <inheritdoc />
    internal partial class CandidateReview : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "candidate_sha",
                schema: "workflow",
                table: "continuations",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "verdict_version_id",
                schema: "workflow",
                table: "continuations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "verification_version_id",
                schema: "workflow",
                table: "continuations",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "candidate_sha",
                schema: "workflow",
                table: "continuations");

            migrationBuilder.DropColumn(
                name: "verdict_version_id",
                schema: "workflow",
                table: "continuations");

            migrationBuilder.DropColumn(
                name: "verification_version_id",
                schema: "workflow",
                table: "continuations");
        }
    }
}
