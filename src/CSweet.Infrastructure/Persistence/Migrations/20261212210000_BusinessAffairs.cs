using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CSweet.Infrastructure.Persistence.Migrations;

[DbContext(typeof(CSweetDbContext))]
[Migration("20261212210000_BusinessAffairs")]
public sealed class BusinessAffairs : Migration
{
    protected override void Up(MigrationBuilder migration)
    {
        migration.CreateTable("AffairsRegisters", t => new
        {
            OrganizationId = t.Column<Guid>(nullable: false),
            Revision = t.Column<long>(nullable: false),
            ProtectedData = t.Column<string>(nullable: false)
        }, constraints: t =>
        {
            t.PrimaryKey("PK_AffairsRegisters", x => x.OrganizationId);
            t.ForeignKey("FK_AffairsRegisters_CoreOrganizations_OrganizationId", x => x.OrganizationId, "CoreOrganizations", "Id", onDelete: ReferentialAction.Cascade);
        });
        migration.CreateTable("AffairsOriginals", t => new
        {
            Id = t.Column<Guid>(nullable: false),
            OrganizationId = t.Column<Guid>(nullable: false),
            ProtectedContent = t.Column<byte[]>(nullable: false)
        }, constraints: t =>
        {
            t.PrimaryKey("PK_AffairsOriginals", x => x.Id);
            t.ForeignKey("FK_AffairsOriginals_CoreOrganizations_OrganizationId", x => x.OrganizationId, "CoreOrganizations", "Id", onDelete: ReferentialAction.Cascade);
        });
        migration.CreateTable("AffairsAccess", t => new
        {
            Id = t.Column<Guid>(nullable: false),
            OrganizationId = t.Column<Guid>(nullable: false),
            ActorId = t.Column<Guid>(nullable: false),
            SubjectId = t.Column<Guid>(nullable: true),
            Action = t.Column<string>(nullable: false),
            At = t.Column<DateTimeOffset>(nullable: false)
        }, constraints: t =>
        {
            t.PrimaryKey("PK_AffairsAccess", x => x.Id);
            t.ForeignKey("FK_AffairsAccess_CoreOrganizations_OrganizationId", x => x.OrganizationId, "CoreOrganizations", "Id", onDelete: ReferentialAction.Cascade);
        });
        migration.CreateIndex("IX_AffairsOriginals_OrganizationId", "AffairsOriginals", "OrganizationId");
        migration.CreateIndex("IX_AffairsAccess_OrganizationId_At", "AffairsAccess", new[] { "OrganizationId", "At" });
    }

    protected override void Down(MigrationBuilder migration)
    {
        migration.DropTable("AffairsAccess");
        migration.DropTable("AffairsOriginals");
        migration.DropTable("AffairsRegisters");
    }
}
