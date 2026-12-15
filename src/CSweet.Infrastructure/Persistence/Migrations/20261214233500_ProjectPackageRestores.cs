using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CSweet.Infrastructure.Persistence.Migrations;

[DbContext(typeof(CSweetDbContext))]
[Migration("20261214233500_ProjectPackageRestores")]
public sealed class ProjectPackageRestores : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>("DependencyProgressAt", "ComputeOperations", nullable: true);
        migrationBuilder.AddColumn<long>("DependencyBytesPerSecond", "ComputeOperations", nullable: true);
        migrationBuilder.CreateTable("ComputeProjectPackages", table => new
        {
            WorkstreamId = table.Column<Guid>(nullable: false),
            OrganizationId = table.Column<Guid>(nullable: false),
            ApprovedBy = table.Column<Guid>(nullable: false),
            UpdatedAt = table.Column<DateTimeOffset>(nullable: false),
            PinsJson = table.Column<string>(nullable: false),
            Revision = table.Column<long>(nullable: false)
        }, constraints: table => table.PrimaryKey("PK_ComputeProjectPackages", x => x.WorkstreamId));
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable("ComputeProjectPackages");
        migrationBuilder.DropColumn("DependencyProgressAt", "ComputeOperations");
        migrationBuilder.DropColumn("DependencyBytesPerSecond", "ComputeOperations");
    }
}
