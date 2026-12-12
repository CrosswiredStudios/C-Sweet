using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CSweet.Infrastructure.Persistence.Migrations;

[DbContext(typeof(CSweetDbContext))]
[Migration("20261212070000_UnboundWorkItemComments")]
public sealed class UnboundWorkItemComments : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE "WorkItemComments" ALTER COLUMN "Body" TYPE text;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        LOCK TABLE "WorkItemComments" IN ACCESS EXCLUSIVE MODE;
        DO $$
        BEGIN
            IF EXISTS (SELECT FROM "WorkItemComments" WHERE length("Body") > 8192) THEN
                RAISE EXCEPTION 'Cannot restore comment length limit without losing content';
            END IF;
        END $$;
        ALTER TABLE "WorkItemComments" ALTER COLUMN "Body" TYPE varchar(8192);
        """);
}
