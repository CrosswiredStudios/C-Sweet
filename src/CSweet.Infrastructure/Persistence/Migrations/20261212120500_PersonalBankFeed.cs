using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CSweet.Infrastructure.Persistence.Migrations;

[DbContext(typeof(CSweetDbContext))]
[Migration("20261212120500_PersonalBankFeed")]
public sealed class PersonalBankFeed : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "PersonalBankConnection",
            columns: t => new
            {
                OrganizationId = t.Column<Guid>(type: "uuid", nullable: false),
                OwnerId = t.Column<Guid>(type: "uuid", nullable: false),
                Revision = t.Column<Guid>(type: "uuid", nullable: false),
                NextRefresh = t.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                ProtectedAccess = t.Column<string>(type: "text", nullable: false),
                ProtectedFeed = t.Column<string>(type: "text", nullable: false)
            },
            constraints: t =>
            {
                t.PrimaryKey("PK_PersonalBankConnection", x => new { x.OrganizationId, x.OwnerId });
                t.ForeignKey("FK_PersonalBankConnection_CoreOrganizationUsers_OwnerId", x => x.OwnerId,
                    "CoreOrganizationUsers", "Id", onDelete: ReferentialAction.Cascade);
            });
        migrationBuilder.CreateIndex("IX_PersonalBankConnection_OwnerId", "PersonalBankConnection", "OwnerId", unique: true);
    }
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("PersonalBankConnection");
}
