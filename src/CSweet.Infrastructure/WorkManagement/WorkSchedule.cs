using CSweet.Domain.Core;
using CSweet.Domain.WorkManagement;
using CSweet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CSweet.Infrastructure.WorkManagement;

// The index lives on the source rows. A new or upgraded row is immediately due,
// and pausing/deleting the source also removes it from discovery.
internal sealed partial class WorkSchedule(CSweetDbContext db, TimeProvider clock, bool delivery)
{
    internal const int PageSize = 100;
    internal sealed record Visit(Guid Id, Guid OrganizationId, long Generation);

    private string Source => delivery ? """ "WorkDeliveryPlans" """ : """ "WorkSprintExecutions" """;
    private string Eligible => delivery ? """ w."Status" = 'Active' """ :
        """ w."Status" IN ('Active', 'AwaitingAcceptance') """;

    // Rank narrow keys, not hydrated graphs. Compute both turns over *all* active
    // peers before filtering due visits. Otherwise a tenant with another unseen
    // plan would keep the same place at the front of a full page indefinitely.
    internal async Task<List<Visit>> PageAsync(bool wake, CancellationToken ct)
    {
        if (!db.Database.IsNpgsql()) return await PortablePageAsync(ct);
        var board = delivery ? """
            COALESCE((SELECT e."BoardId" FROM "WorkDeliveryExecutions" e
                WHERE e."PlanId" = w."Id" AND e."ScopeRevision" = w."ScopeRevision"
                ORDER BY e."BoardId" LIMIT 1), w."WorkstreamId")
            """ : """ w."BoardId" """;
        var started = delivery ? """ w."CreatedAt" """ : """ w."StartedAt" """;
        var urgent = delivery ? """
            EXISTS (SELECT 1 FROM "WorkDeliveryExecutions" e
                    WHERE e."PlanId" = w."Id" AND e."ScopeRevision" = w."ScopeRevision"
                      AND e."Status" IN ('WaitingForRepairs', 'Blocked'))
            """ : """ w."Status" = 'AwaitingAcceptance' """;
        // Only closed identifier/enum fragments above are interpolated. All
        // dynamic parameters go through Npgsql.
        var sql = $$"""
            WITH active AS (
                SELECT w."Id", w."OrganizationId", w."ScheduleGeneration" AS "Generation",
                    {{board}} AS board, {{urgent}} AS urgent,
                    w."ExaminedAt" AS seen, COALESCE(w."ExaminedAt", {{started}}) AS age,
                    w."NextExaminationAt" AS due, w."ScheduleExpiresAt" AS expiry
                FROM {{Source}} w JOIN "CoreOrganizations" o ON o."Id" = w."OrganizationId"
                WHERE {{Eligible}} AND o."Status" = 'Active'
            ), turns AS (
                SELECT *, max(seen) OVER (PARTITION BY "OrganizationId") AS business_turn,
                    max(seen) OVER (PARTITION BY "OrganizationId", board) AS board_turn FROM active
            ), boards AS (
                SELECT *, row_number() OVER (PARTITION BY "OrganizationId", board ORDER BY
                    (age <= statement_timestamp() - interval '2 minutes' OR urgent) DESC, age, "Id") AS position
                FROM turns WHERE (expiry IS NULL OR expiry <= statement_timestamp())
                    AND ({0} OR due IS NULL OR due <= statement_timestamp())
            ), businesses AS (
                SELECT *, row_number() OVER (PARTITION BY "OrganizationId" ORDER BY
                    position, (age <= statement_timestamp() - interval '2 minutes') DESC, board_turn NULLS FIRST, age, board, "Id") AS round
                FROM boards
            )
            SELECT "Id", "OrganizationId", "Generation" FROM businesses
            ORDER BY round, (age <= statement_timestamp() - interval '2 minutes') DESC, business_turn NULLS FIRST, age, "OrganizationId", "Id"
            LIMIT {1}
            """;
        return await db.Database.SqlQueryRaw<Visit>(sql, wake, PageSize).ToListAsync(ct);
    }

    internal async Task<bool> ClaimAsync(Visit visit, CancellationToken ct)
    {
        if (!db.Database.IsNpgsql()) return true;
        // One autocommitted statement per started visit. Never lease a whole page
        // behind a slow provider. A racing host with the old generation must lose.
        var sql = $$"""
            WITH candidate AS (
                SELECT w."Id" FROM {{Source}} w JOIN "CoreOrganizations" o ON o."Id" = w."OrganizationId"
                WHERE w."Id" = {0} AND w."OrganizationId" = {1} AND o."Status" = 'Active'
                  AND {{Eligible}} AND w."ScheduleGeneration" = {2}
                  AND (w."ScheduleExpiresAt" IS NULL OR w."ScheduleExpiresAt" <= statement_timestamp())
                FOR UPDATE OF w SKIP LOCKED
            )
            UPDATE {{Source}} w SET "ScheduleGeneration" = "ScheduleGeneration" + 1,
                "ScheduleExpiresAt" = statement_timestamp() + interval '60 seconds',
                "ExaminedAt" = statement_timestamp(), "NextExaminationAt" = NULL
            FROM candidate c WHERE w."Id" = c."Id"
            """;
        return await db.Database.ExecuteSqlRawAsync(sql, [visit.Id, visit.OrganizationId, visit.Generation], ct) == 1;
    }

    internal async Task FinishAsync(Visit visit, bool changed, CancellationToken ct)
    {
        if (!db.Database.IsNpgsql())
        {
            var entry = delivery
                ? (Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry)db.Entry(await db.WorkDeliveryPlans.FindAsync([visit.Id], ct)
                    ?? throw new DbUpdateConcurrencyException())
                : db.Entry(await db.WorkSprintExecutions.FindAsync([visit.Id], ct) ?? throw new DbUpdateConcurrencyException());
            entry.Property("ExaminedAt").CurrentValue = clock.GetUtcNow();
            entry.Property("ScheduleGeneration").CurrentValue = visit.Generation + 1;
            await db.SaveChangesAsync(ct);
            return;
        }
        var sql = $$"""
            UPDATE {{Source}} SET "ScheduleExpiresAt" = NULL,
                "NextExaminationAt" = statement_timestamp() + CASE WHEN {2} THEN interval '0' ELSE interval '5 seconds' END
            WHERE "Id" = {0} AND "ScheduleGeneration" = {1}
            """;
        await db.Database.ExecuteSqlRawAsync(sql, [visit.Id, visit.Generation + 1, changed], ct);
    }

    // Fence dispatch in its write transaction. Compare expiry against database
    // time after provider reads, even in a transaction with an older snapshot.
    internal async Task RequireCurrentAsync(Visit visit, CancellationToken ct)
    {
        if (!db.Database.IsNpgsql()) return;
        var sql = $$"""
            SELECT w."Id" AS "Value" FROM {{Source}} w JOIN "CoreOrganizations" o ON o."Id" = w."OrganizationId"
            WHERE w."Id" = {0} AND w."OrganizationId" = {1} AND o."Status" = 'Active'
              AND {{Eligible}} AND w."ScheduleGeneration" = {2} AND w."ScheduleExpiresAt" > clock_timestamp()
            FOR UPDATE OF w FOR SHARE OF o
            """;
        if ((await db.Database.SqlQueryRaw<Guid>(sql, visit.Id, visit.OrganizationId, visit.Generation + 1)
            .ToListAsync(ct)).Count != 1)
            throw new DbUpdateConcurrencyException("The scheduler claim or business authority changed.");
    }

    // The agent harness uses the EF memory provider with a controllable clock.
    // Persist turns through the same model so a fresh host sees the same order.
    private sealed record Key(Guid Id, Guid Business, Guid Board, DateTimeOffset Started,
        DateTimeOffset? Seen, long Generation, bool Urgent);

    private async Task<List<Visit>> PortablePageAsync(CancellationToken ct)
    {
        var rows = delivery
            ? await db.WorkDeliveryPlans.AsNoTracking().Where(p => p.Status == "Active")
                .Select(p => new Key(p.Id, p.OrganizationId,
                    p.Executions.Where(e => e.ScopeRevision == p.ScopeRevision).OrderBy(e => e.BoardId)
                        .Select(e => (Guid?)e.BoardId).FirstOrDefault() ?? p.WorkstreamId,
                    p.CreatedAt, EF.Property<DateTimeOffset?>(p, "ExaminedAt"), EF.Property<long>(p, "ScheduleGeneration"),
                    p.Executions.Any(e => e.ScopeRevision == p.ScopeRevision &&
                        (e.Status == "WaitingForRepairs" || e.Status == "Blocked")))).ToListAsync(ct)
            : await db.WorkSprintExecutions.AsNoTracking().Where(r => r.Status == WorkSprintExecutionStatus.Active ||
                    r.Status == WorkSprintExecutionStatus.AwaitingAcceptance)
                .Select(r => new Key(r.Id, r.OrganizationId, r.BoardId, r.StartedAt,
                    EF.Property<DateTimeOffset?>(r, "ExaminedAt"), EF.Property<long>(r, "ScheduleGeneration"),
                    r.Status == WorkSprintExecutionStatus.AwaitingAcceptance)).ToListAsync(ct);
        var disabled = await db.CoreOrganizations.AsNoTracking().Where(o => o.Status != OrganizationStatus.Active &&
            o.Status != OrganizationStatus.Draft).Select(o => o.Id).ToListAsync(ct);
        var aged = clock.GetUtcNow().AddMinutes(-2);
        return rows.Where(r => !disabled.Contains(r.Business)).GroupBy(r => r.Business)
            .SelectMany(business => business.GroupBy(r => r.Board)
                .SelectMany(board => board.OrderByDescending(r => r.Urgent || (r.Seen ?? r.Started) <= aged)
                    .ThenBy(r => r.Seen ?? r.Started).ThenBy(r => r.Id)
                    .Select((row, position) => new { row, position, turn = board.Max(r => r.Seen) }))
                .OrderBy(x => x.position).ThenByDescending(x => (x.row.Seen ?? x.row.Started) <= aged).ThenBy(x => x.turn).ThenBy(x => x.row.Seen ?? x.row.Started)
                .ThenBy(x => x.row.Board).ThenBy(x => x.row.Id)
                .Select((x, round) => new { x.row, round, turn = business.Max(r => r.Seen) }))
            .OrderBy(x => x.round).ThenByDescending(x => (x.row.Seen ?? x.row.Started) <= aged).ThenBy(x => x.turn).ThenBy(x => x.row.Seen ?? x.row.Started)
            .ThenBy(x => x.row.Business).ThenBy(x => x.row.Id).Take(PageSize)
            .Select(x => new Visit(x.row.Id, x.row.Business, x.row.Generation)).ToList();
    }
}
