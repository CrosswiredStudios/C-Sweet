using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CSweet.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ConsolidatedModelRunEvidence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "EvidenceDigest",
                table: "AgentRunLogs",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "InspectionHostId",
                table: "AgentRunLogs",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ModelRunEvidence",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ProtectedPayload = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ModelRunEvidence", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ModelRunEvidence_AgentRunLogs_Id",
                        column: x => x.Id,
                        principalTable: "AgentRunLogs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.Sql("""
                CREATE FUNCTION guard_model_run_evidence() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP = 'UPDATE' THEN
                        RAISE EXCEPTION 'Committed model evidence cannot be replaced';
                    END IF;
                    PERFORM 1 FROM "AgentRunLogs" WHERE "Id" = NEW."Id" AND "MemoryErasedAt" IS NULL FOR SHARE;
                    IF NOT FOUND THEN RAISE EXCEPTION 'Model evidence has no unerased parent'; END IF;
                    RETURN NEW;
                END $$;
                CREATE TRIGGER guard_model_run_evidence BEFORE INSERT OR UPDATE ON "ModelRunEvidence"
                    FOR EACH ROW EXECUTE FUNCTION guard_model_run_evidence();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ModelRunEvidence");
            migrationBuilder.Sql("DROP FUNCTION guard_model_run_evidence();");

            migrationBuilder.DropColumn(
                name: "EvidenceDigest",
                table: "AgentRunLogs");

            migrationBuilder.DropColumn(
                name: "InspectionHostId",
                table: "AgentRunLogs");
        }
    }
}
