using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CSweet.Infrastructure.Persistence.Migrations;

[DbContext(typeof(CSweetDbContext))]
[Migration("20261212234000_FinanceBooks")]
public sealed class FinanceBooks : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable("FinanceBook", t => new
        {
            OrganizationId = t.Column<Guid>("uuid", nullable: false),
            MemberKey = t.Column<Guid>("uuid", nullable: false),
            Currency = t.Column<string>("character varying(3)", maxLength: 3, nullable: false),
            Revision = t.Column<Guid>("uuid", nullable: false),
            Payload = t.Column<byte[]>("bytea", nullable: false)
        }, constraints: t =>
        {
            t.PrimaryKey("PK_FinanceBook", x => new { x.OrganizationId, x.MemberKey, x.Currency });
            t.ForeignKey("FK_FinanceBook_CoreOrganizations_OrganizationId", x => x.OrganizationId,
                "CoreOrganizations", "Id", onDelete: ReferentialAction.Cascade);
        });
    }
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("FinanceBook");
}
