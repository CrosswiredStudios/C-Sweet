using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CSweet.Infrastructure.Persistence.Migrations;

[DbContext(typeof(CSweetDbContext))]
[Migration("20261212080000_MediaJobOrigins")]
public sealed class MediaJobOrigins : Migration
{
    private static readonly string[] Columns = ["ConversationId", "MessageId", "DelegationId", "AssignmentWorkId"];

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        foreach (var column in Columns)
            migrationBuilder.AddColumn<Guid>(name: column, table: "GenAiJobs", type: "uuid", nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        foreach (var column in Columns) migrationBuilder.DropColumn(column, "GenAiJobs");
    }
}
