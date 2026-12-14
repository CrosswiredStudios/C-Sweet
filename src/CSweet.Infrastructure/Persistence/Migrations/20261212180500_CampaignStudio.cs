using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CSweet.Infrastructure.Persistence.Migrations;

[DbContext(typeof(CSweetDbContext))]
[Migration("20261212180500_CampaignStudio")]
public sealed class CampaignStudio : Migration
{
    protected override void Up(MigrationBuilder m)
    {
        m.CreateTable("CampaignWorkspaces", t => new
            {
                OrganizationId = t.Column<Guid>(type: "uuid", nullable: false),
                OwnerId = t.Column<Guid>(type: "uuid", nullable: false),
                Revision = t.Column<long>(type: "bigint", nullable: false),
                Content = t.Column<string>(type: "text", nullable: false),
                UpdatedAt = t.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                NextReview = t.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            }, constraints: t =>
            {
                t.PrimaryKey("PK_CampaignWorkspaces", x => x.OrganizationId);
                t.ForeignKey("FK_CampaignWorkspaces_CoreOrganizations_OrganizationId", x => x.OrganizationId, "CoreOrganizations", "Id", onDelete: ReferentialAction.Cascade);
            });
        m.CreateTable("CampaignLinks", t => new
            {
                Id = t.Column<Guid>(type: "uuid", nullable: false),
                OrganizationId = t.Column<Guid>(type: "uuid", nullable: false),
                OwnerId = t.Column<Guid>(type: "uuid", nullable: false),
                CampaignId = t.Column<Guid>(type: "uuid", nullable: false),
                Content = t.Column<string>(type: "text", nullable: false),
                Active = t.Column<bool>(type: "boolean", nullable: false),
                KeyHash = t.Column<string>(type: "text", nullable: true),
                Visits = t.Column<int>(type: "integer", nullable: false),
                Clicks = t.Column<int>(type: "integer", nullable: false)
            }, constraints: t =>
            {
                t.PrimaryKey("PK_CampaignLinks", x => x.Id);
                t.ForeignKey("FK_CampaignLinks_CoreOrganizations_OrganizationId", x => x.OrganizationId, "CoreOrganizations", "Id", onDelete: ReferentialAction.Cascade);
            });
        m.CreateTable("CampaignSignals", t => new
            {
                Id = t.Column<Guid>(type: "uuid", nullable: false),
                OrganizationId = t.Column<Guid>(type: "uuid", nullable: false),
                LinkId = t.Column<Guid>(type: "uuid", nullable: false),
                Kind = t.Column<string>(type: "text", nullable: false),
                Key = t.Column<string>(type: "text", nullable: false),
                Evidence = t.Column<string>(type: "text", nullable: false),
                Revenue = t.Column<decimal>(type: "numeric", nullable: false),
                NewCustomer = t.Column<bool>(type: "boolean", nullable: false),
                At = t.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            }, constraints: t =>
            {
                t.PrimaryKey("PK_CampaignSignals", x => x.Id);
                t.ForeignKey("FK_CampaignSignals_CampaignLinks_LinkId", x => x.LinkId, "CampaignLinks", "Id", onDelete: ReferentialAction.Cascade);
            });
        m.CreateIndex("IX_CampaignWorkspaces_NextReview", "CampaignWorkspaces", "NextReview");
        m.CreateIndex("IX_CampaignLinks_OrganizationId", "CampaignLinks", "OrganizationId");
        m.CreateIndex("IX_CampaignSignals_LinkId", "CampaignSignals", "LinkId");
        m.CreateIndex("IX_CampaignSignals_OrganizationId_Key", "CampaignSignals", new[] { "OrganizationId", "Key" }, unique: true);
    }

    protected override void Down(MigrationBuilder m)
    {
        m.DropTable("CampaignSignals");
        m.DropTable("CampaignLinks");
        m.DropTable("CampaignWorkspaces");
    }
}
