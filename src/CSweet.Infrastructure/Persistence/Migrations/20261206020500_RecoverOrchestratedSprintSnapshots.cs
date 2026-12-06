using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CSweet.Infrastructure.Persistence.Migrations;

[DbContext(typeof(CSweetDbContext))]
[Migration("20261206020500_RecoverOrchestratedSprintSnapshots")]
public sealed class RecoverOrchestratedSprintSnapshots : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        INSERT INTO "WorkSprintSnapshots" ("Id", "OrganizationId", "BoardId", "SprintId", "SprintName", "Goal",
            "StartedAt", "CompletedAt", "CapacityPoints", "CommittedItemCount", "CompletedItemCount",
            "CommittedPoints", "CompletedPoints", "ScopeJson", "CreatedAt")
        SELECT gen_random_uuid(), s."OrganizationId", s."BoardId", s."Id", s."Name", s."Goal",
            s."StartedAt", s."CompletedAt", s."CapacityPoints", items.total, items.done,
            items.points, items.done_points, items.scope, CURRENT_TIMESTAMP
        FROM "WorkSprints" s
        JOIN "WorkSprintExecutions" e ON e."SprintId" = s."Id" AND e."Status" = 'Completed'
        CROSS JOIN LATERAL (
            SELECT count(*) AS total, count(*) FILTER (WHERE i."Status" = 'Completed') AS done,
                coalesce(sum(t."EstimatePoints"), 0) AS points,
                coalesce(sum(t."EstimatePoints") FILTER (WHERE i."Status" = 'Completed'), 0) AS done_points,
                coalesce(jsonb_agg(jsonb_build_object('itemId', t."Id", 'kind', t."Kind", 'title', t."Title",
                    'status', i."Status", 'estimatePoints', t."EstimatePoints", 'completed', i."Status" = 'Completed')
                    ORDER BY t."BoardRank", t."Id"), '[]'::jsonb)::text AS scope,
                bool_and(i."Status" IN ('Completed', 'Cancelled') AND t."UpdatedAt" <= s."CompletedAt") AS reconstructable
            FROM "WorkItemExecutions" i JOIN "CoreWorkTasks" t ON t."Id" = i."WorkItemId"
            WHERE i."SprintExecutionId" = e."Id"
        ) items
        WHERE s."Status" = 'Completed' AND s."CompletedAt" = e."CompletedAt"
            AND s."UpdatedAt" <= s."CompletedAt" AND items.reconstructable
            AND NOT EXISTS (SELECT 1 FROM "WorkSprintSnapshots" saved WHERE saved."SprintId" = s."Id")
        ON CONFLICT ("SprintId") DO NOTHING;
        """);

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // A recovered completion record is historical evidence and survives a code rollback.
    }
}
