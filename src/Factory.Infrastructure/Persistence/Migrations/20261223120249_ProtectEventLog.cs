using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Factory.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    internal partial class ProtectEventLog : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE FUNCTION infrastructure.reject_event_log_change() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'Event history is append-only';
                END;
                $$;

                CREATE TRIGGER protect_event_log
                BEFORE UPDATE OR DELETE OR TRUNCATE ON infrastructure.event_log
                FOR EACH STATEMENT EXECUTE FUNCTION infrastructure.reject_event_log_change();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER protect_event_log ON infrastructure.event_log;
                DROP FUNCTION infrastructure.reject_event_log_change();
                """);
        }
    }
}
