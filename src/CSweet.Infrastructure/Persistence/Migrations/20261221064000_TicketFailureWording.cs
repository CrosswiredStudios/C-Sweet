using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CSweet.Infrastructure.Persistence.Migrations;

[DbContext(typeof(CSweetDbContext))]
[Migration("20261221064000_TicketFailureWording")]
public sealed class TicketFailureWording : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>("FailureExplanationRequest", "WorkItemComments", maxLength: 64, nullable: true);
        migrationBuilder.AddColumn<string>("FailureExplanation", "WorkItemComments", maxLength: 240, nullable: true);
        migrationBuilder.CreateIndex("IX_WorkItemComments_CreatedAt", "WorkItemComments", "CreatedAt",
            filter: "\"FailureExplanationRequest\" IS NOT NULL");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex("IX_WorkItemComments_CreatedAt", "WorkItemComments");
        migrationBuilder.DropColumn("FailureExplanationRequest", "WorkItemComments");
        migrationBuilder.DropColumn("FailureExplanation", "WorkItemComments");
    }
}
