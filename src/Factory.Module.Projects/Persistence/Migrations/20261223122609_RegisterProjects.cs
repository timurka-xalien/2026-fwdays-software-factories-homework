using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Factory.Module.Projects.Persistence.Migrations
{
    /// <inheritdoc />
    internal partial class RegisterProjects : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "projects");

            migrationBuilder.CreateTable(
                name: "projects",
                schema: "projects",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    archived_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_projects", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "configuration_versions",
                schema: "projects",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "statement_timestamp()"),
                    attempt_limit = table.Column<int>(type: "integer", nullable: false),
                    billing = table.Column<string>(type: "text", nullable: false),
                    on_quota_exhaustion = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_configuration_versions", x => x.id);
                    table.CheckConstraint("positive_attempt_limit", "attempt_limit > 0");
                    table.ForeignKey(
                        name: "FK_configuration_versions_projects_project_id",
                        column: x => x.project_id,
                        principalSchema: "projects",
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_configuration_versions_project_id_revision",
                schema: "projects",
                table: "configuration_versions",
                columns: new[] { "project_id", "revision" },
                unique: true);

            migrationBuilder.Sql("""
                CREATE FUNCTION projects.reject_configuration_change() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'Configuration versions are append-only';
                END;
                $$;

                CREATE TRIGGER protect_configuration_versions
                BEFORE UPDATE OR DELETE OR TRUNCATE ON projects.configuration_versions
                FOR EACH STATEMENT EXECUTE FUNCTION projects.reject_configuration_change();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER protect_configuration_versions ON projects.configuration_versions;
                DROP FUNCTION projects.reject_configuration_change();
                """);

            migrationBuilder.DropTable(
                name: "configuration_versions",
                schema: "projects");

            migrationBuilder.DropTable(
                name: "projects",
                schema: "projects");
        }
    }
}
