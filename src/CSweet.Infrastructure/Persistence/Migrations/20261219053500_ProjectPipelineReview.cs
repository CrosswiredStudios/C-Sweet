using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CSweet.Infrastructure.Persistence.Migrations;

[DbContext(typeof(CSweetDbContext))]
[Migration("20261219053500_ProjectPipelineReview")]
public sealed class ProjectPipelineReview : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>("AssessmentId", "ProjectPipeline", nullable: true);
        migrationBuilder.AddColumn<Guid>("ReviewedBy", "ProjectPipeline", nullable: true);
        migrationBuilder.AddColumn<DateTimeOffset>("ReviewedAt", "ProjectPipeline", nullable: true);
        migrationBuilder.AddColumn<string>("ReviewNote", "ProjectPipeline", nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn("AssessmentId", "ProjectPipeline");
        migrationBuilder.DropColumn("ReviewedBy", "ProjectPipeline");
        migrationBuilder.DropColumn("ReviewedAt", "ProjectPipeline");
        migrationBuilder.DropColumn("ReviewNote", "ProjectPipeline");
    }
}
