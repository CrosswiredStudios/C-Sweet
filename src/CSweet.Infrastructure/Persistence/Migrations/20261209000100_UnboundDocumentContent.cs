using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CSweet.Infrastructure.Persistence.Migrations;

[DbContext(typeof(CSweetDbContext))]
[Migration("20261209000100_UnboundDocumentContent")]
public sealed class UnboundDocumentContent : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE "CoreArtifacts" ALTER COLUMN "Content" TYPE text;
        ALTER TABLE "ArtifactRevisions" ALTER COLUMN "Content" TYPE text;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        LOCK TABLE "CoreArtifacts", "ArtifactRevisions" IN ACCESS EXCLUSIVE MODE;
        DO $$
        BEGIN
            IF EXISTS (SELECT FROM "CoreArtifacts" WHERE length("Content") > 131072)
                OR EXISTS (SELECT FROM "ArtifactRevisions" WHERE length("Content") > 131072) THEN
                RAISE EXCEPTION 'Cannot restore document length limit without losing content';
            END IF;
        END $$;
        ALTER TABLE "CoreArtifacts" ALTER COLUMN "Content" TYPE varchar(131072);
        ALTER TABLE "ArtifactRevisions" ALTER COLUMN "Content" TYPE varchar(131072);
        """);
}
