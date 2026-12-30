using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CSweet.Infrastructure.Persistence.Migrations;

[DbContext(typeof(CSweetDbContext))]
[Migration("20261229190000_RequiredOutcomes")]
public sealed class RequiredOutcomes : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.CreateTable("WorkOutcomeRecords", table => new
        {
            OrganizationId = table.Column<Guid>(nullable: false),
            WorkstreamId = table.Column<Guid>(nullable: false),
            Key = table.Column<string>(maxLength: 100, nullable: false),
            Revision = table.Column<long>(nullable: false),
            ApprovedRevision = table.Column<long>(nullable: false),
            ActorId = table.Column<Guid>(nullable: true),
            CreatedAt = table.Column<DateTimeOffset>(nullable: false),
            DataJson = table.Column<string>(type: "text", nullable: false)
        }, constraints: table => table.PrimaryKey("PK_WorkOutcomeRecords",
            row => new { row.OrganizationId, row.WorkstreamId, row.Key, row.Revision }));

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropTable("WorkOutcomeRecords");
}
