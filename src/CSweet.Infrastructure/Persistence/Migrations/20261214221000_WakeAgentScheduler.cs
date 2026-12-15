using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CSweet.Infrastructure.Persistence.Migrations;

[DbContext(typeof(CSweetDbContext))]
[Migration("20261214221000_WakeAgentScheduler")]
public sealed class WakeAgentScheduler : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        if (ActiveProvider != "Npgsql.EntityFrameworkCore.PostgreSQL") return;
        // One payload-free hint per committing transaction, even for a batch of assignments.
        migrationBuilder.Sql("""
            CREATE FUNCTION csweet_wake_scheduler() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                PERFORM pg_notify('csweet_agent_ready', '');
                RETURN NULL;
            END;
            $$;
            CREATE TRIGGER csweet_work_pending AFTER INSERT ON "AgentWorkItems"
                FOR EACH ROW WHEN (NEW."Status" = 'Pending' AND NEW."AvailableAt" <= statement_timestamp()
                    AND NEW."DeadlineAt" > statement_timestamp()) EXECUTE FUNCTION csweet_wake_scheduler();
            CREATE TRIGGER csweet_work_requeued AFTER UPDATE OF "Status", "AvailableAt" ON "AgentWorkItems"
                FOR EACH ROW WHEN (NEW."Status" = 'Pending' AND NEW."AvailableAt" <= statement_timestamp()
                    AND NEW."DeadlineAt" > statement_timestamp()
                    AND (OLD."Status" IS DISTINCT FROM NEW."Status" OR OLD."AvailableAt" IS DISTINCT FROM NEW."AvailableAt"))
                EXECUTE FUNCTION csweet_wake_scheduler();
            CREATE TRIGGER csweet_capacity_released AFTER UPDATE OF "Status" ON "AgentRuntimeInstances"
                FOR EACH ROW WHEN (OLD."Status" IN ('Running','Stopping','CompletionReported','WaitingForMcpSession','Starting')
                    AND NEW."Status" NOT IN ('Queued','Starting','WaitingForMcpSession','Running','CompletionReported','Stopping'))
                EXECUTE FUNCTION csweet_wake_scheduler();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        if (ActiveProvider != "Npgsql.EntityFrameworkCore.PostgreSQL") return;
        migrationBuilder.Sql("""
            DROP TRIGGER csweet_capacity_released ON "AgentRuntimeInstances";
            DROP TRIGGER csweet_work_requeued ON "AgentWorkItems";
            DROP TRIGGER csweet_work_pending ON "AgentWorkItems";
            DROP FUNCTION csweet_wake_scheduler();
            """);
    }
}
