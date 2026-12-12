using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CSweet.Infrastructure.Persistence.Migrations;

[DbContext(typeof(CSweetDbContext))]
[Migration("20261212235500_FinanceDeliveries")]
public sealed class FinanceDeliveries : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable("FinanceDelivery", t => new
        {
            OrganizationId = t.Column<Guid>("uuid", nullable: false),
            MemberKey = t.Column<Guid>("uuid", nullable: false),
            Currency = t.Column<string>("character varying(3)", maxLength: 3, nullable: false),
            Recipient = t.Column<Guid>("uuid", nullable: false),
            Source = t.Column<Guid>("uuid", nullable: false),
            External = t.Column<bool>("boolean", nullable: false),
            Ready = t.Column<bool>("boolean", nullable: false),
            Due = t.Column<DateOnly>("date", nullable: false)
        }, constraints: t =>
        {
            t.PrimaryKey("PK_FinanceDelivery", x => new { x.OrganizationId, x.MemberKey, x.Currency, x.Recipient, x.Source, x.External });
            t.ForeignKey("FK_FinanceDelivery_FinanceBook_OrganizationId_MemberKey_Currency",
                x => new { x.OrganizationId, x.MemberKey, x.Currency }, "FinanceBook",
                new[] { "OrganizationId", "MemberKey", "Currency" }, onDelete: ReferentialAction.Cascade);
        });
        migrationBuilder.CreateIndex("IX_FinanceDelivery_Ready_Due","FinanceDelivery",new[]{"Ready","Due"});
        migrationBuilder.CreateIndex("IX_FinanceDelivery_Recipient_External_Ready_Due","FinanceDelivery",
            new[]{"Recipient","External","Ready","Due"});
    }

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("FinanceDelivery");
}
