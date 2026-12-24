using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Factory.Module.Projects.Persistence.Migrations
{
    /// <inheritdoc />
    internal partial class VerificationProfile : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "verification_profile",
                schema: "projects",
                table: "configuration_versions",
                type: "text",
                nullable: false,
                defaultValue: "TwoFileDotnetV1");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "verification_profile",
                schema: "projects",
                table: "configuration_versions");
        }
    }
}
