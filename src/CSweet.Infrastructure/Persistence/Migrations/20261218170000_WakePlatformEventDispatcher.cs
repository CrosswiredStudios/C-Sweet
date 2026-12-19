using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CSweet.Infrastructure.Persistence.Migrations;

[DbContext(typeof(CSweetDbContext))]
[Migration("20261218170000_WakePlatformEventDispatcher")]
public sealed class WakePlatformEventDispatcher : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        if (ActiveProvider != "Npgsql.EntityFrameworkCore.PostgreSQL") return;
        migrationBuilder.Sql("""
            CREATE FUNCTION csweet_wake_platform_dispatcher() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                PERFORM pg_notify('csweet_platform_event_ready', '');
                RETURN NULL;
            END;
            $$;
            CREATE TRIGGER csweet_platform_event_pending AFTER INSERT ON "AgentPlatformEventOutbox"
                FOR EACH ROW WHEN (NEW."Status" = 'Pending' AND NEW."NextAttemptAt" <= statement_timestamp())
                EXECUTE FUNCTION csweet_wake_platform_dispatcher();
            CREATE TRIGGER csweet_platform_event_requeued AFTER UPDATE OF "Status", "NextAttemptAt" ON "AgentPlatformEventOutbox"
                FOR EACH ROW WHEN (NEW."Status" = 'Pending' AND NEW."NextAttemptAt" <= statement_timestamp()
                    AND (OLD."Status" IS DISTINCT FROM NEW."Status" OR OLD."NextAttemptAt" IS DISTINCT FROM NEW."NextAttemptAt"))
                EXECUTE FUNCTION csweet_wake_platform_dispatcher();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        if (ActiveProvider != "Npgsql.EntityFrameworkCore.PostgreSQL") return;
        migrationBuilder.Sql("""
            DROP TRIGGER csweet_platform_event_requeued ON "AgentPlatformEventOutbox";
            DROP TRIGGER csweet_platform_event_pending ON "AgentPlatformEventOutbox";
            DROP FUNCTION csweet_wake_platform_dispatcher();
            """);
    }
}
