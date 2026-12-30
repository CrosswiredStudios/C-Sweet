using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CSweet.Infrastructure.Persistence.Migrations;

[DbContext(typeof(CSweetDbContext))]
[Migration("20261229170000_FairWorkScheduling")]
public sealed class FairWorkScheduling : Migration
{
    private static readonly string[] Tables = ["WorkDeliveryPlans", "WorkSprintExecutions"];

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>("StaffingExaminedAt", "AgentWorkItems", nullable: true);
        foreach (var table in Tables)
        {
            migrationBuilder.AddColumn<long>("ScheduleGeneration", table, nullable: false, defaultValue: 0L);
            foreach (var column in new[] { "ExaminedAt", "NextExaminationAt", "ScheduleExpiresAt" })
                migrationBuilder.AddColumn<DateTimeOffset>(column, table, nullable: true);
            migrationBuilder.CreateIndex($"IX_{table}_Status_NextExaminationAt_OrganizationId_Id", table,
                ["Status", "NextExaminationAt", "OrganizationId", "Id"]);
        }
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn("StaffingExaminedAt", "AgentWorkItems");
        foreach (var table in Tables)
        {
            migrationBuilder.DropIndex($"IX_{table}_Status_NextExaminationAt_OrganizationId_Id", table);
            foreach (var column in new[] { "ScheduleGeneration", "ExaminedAt", "NextExaminationAt", "ScheduleExpiresAt" })
                migrationBuilder.DropColumn(column, table);
        }
    }
}
