using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Factory.Module.Projects.Persistence.Migrations
{
    /// <inheritdoc />
    internal partial class MockPermission : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "allow_secondary_mock_subscription",
                schema: "projects",
                table: "configuration_versions",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "allow_secondary_mock_subscription",
                schema: "projects",
                table: "configuration_versions");
        }
    }
}
