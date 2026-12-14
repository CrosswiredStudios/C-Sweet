using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CSweet.Infrastructure.Persistence.Migrations;

[DbContext(typeof(CSweetDbContext))]
[Migration("20261214073100_WakeWorkOrchestration")]
public sealed class WakeWorkOrchestration : Migration
{
    // AgentHost and the API do not share an in-memory channel. Notify only on
    // material transitions. PostgreSQL coalesces identical hints per transaction.
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        if (ActiveProvider != "Npgsql.EntityFrameworkCore.PostgreSQL") return;
        migrationBuilder.Sql("""
            CREATE FUNCTION csweet_wake_work() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                PERFORM pg_notify('csweet_work_ready', '');
                RETURN NULL;
            END;
            $$;
            CREATE TRIGGER csweet_stage_result AFTER UPDATE OF "Status" ON "AgentWorkItems"
                FOR EACH ROW WHEN (NEW."SourceType" = 'WorkStageExecution' AND NEW."Status" IS DISTINCT FROM OLD."Status"
                    AND NEW."Status" IN ('Completed','DeadLetter','Cancelled'))
                EXECUTE FUNCTION csweet_wake_work();
            CREATE TRIGGER csweet_ticket_reply AFTER INSERT ON "WorkItemComments"
                FOR EACH ROW WHEN (NEW."Kind" = 'discussion.reply') EXECUTE FUNCTION csweet_wake_work();
            CREATE TRIGGER csweet_execution_change AFTER INSERT ON "WorkOrchestrationEvents"
                FOR EACH STATEMENT EXECUTE FUNCTION csweet_wake_work();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        if (ActiveProvider != "Npgsql.EntityFrameworkCore.PostgreSQL") return;
        migrationBuilder.Sql("""
            DROP TRIGGER csweet_execution_change ON "WorkOrchestrationEvents";
            DROP TRIGGER csweet_ticket_reply ON "WorkItemComments";
            DROP TRIGGER csweet_stage_result ON "AgentWorkItems";
            DROP FUNCTION csweet_wake_work();
            """);
    }
}
