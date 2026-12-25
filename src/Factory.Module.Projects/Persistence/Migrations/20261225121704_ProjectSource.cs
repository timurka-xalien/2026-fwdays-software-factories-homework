using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Factory.Module.Projects.Persistence.Migrations
{
    /// <inheritdoc />
    internal partial class ProjectSource : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "source",
                schema: "projects",
                table: "configuration_versions",
                type: "jsonb",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "source",
                schema: "projects",
                table: "configuration_versions");
        }
    }
}
