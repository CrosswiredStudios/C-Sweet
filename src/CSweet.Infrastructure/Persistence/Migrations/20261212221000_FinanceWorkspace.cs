using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CSweet.Infrastructure.Persistence.Migrations;

[DbContext(typeof(CSweetDbContext))]
[Migration("20261212221000_FinanceWorkspace")]
public sealed class FinanceWorkspace : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable("FinanceRecord", t => new
        {
            Id = t.Column<string>("text", nullable: false),
            OrganizationId = t.Column<Guid>("uuid", nullable: false),
            BusinessId = t.Column<Guid>("uuid", nullable: true),
            OwnerId = t.Column<Guid>("uuid", nullable: true),
            ProtectedReview = t.Column<string>("text", nullable: false),
            ProtectedReceipt = t.Column<byte[]>("bytea", nullable: true)
        }, constraints: t =>
        {
            t.PrimaryKey("PK_FinanceRecord", x => x.Id);
            t.CheckConstraint("CK_FinanceRecord_Owner", """("BusinessId" IS NOT NULL AND "BusinessId" = "OrganizationId" AND "OwnerId" IS NULL) OR ("OwnerId" IS NOT NULL AND "BusinessId" IS NULL)""");
            t.ForeignKey("FK_FinanceRecord_BankConnection_BusinessId", x => x.BusinessId,
                "BankConnection", "OrganizationId", onDelete: ReferentialAction.Cascade);
            t.ForeignKey("FK_FinanceRecord_PersonalBankConnection_OrganizationId_OwnerId",
                x => new { x.OrganizationId, x.OwnerId }, "PersonalBankConnection",
                new[] { "OrganizationId", "OwnerId" }, onDelete: ReferentialAction.Cascade);
        });
        migrationBuilder.CreateIndex("IX_FinanceRecord_BusinessId", "FinanceRecord", "BusinessId");
        migrationBuilder.CreateIndex("IX_FinanceRecord_OrganizationId_OwnerId", "FinanceRecord", new[] { "OrganizationId", "OwnerId" });
    }

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("FinanceRecord");
}
