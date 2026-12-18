using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CSweet.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ProjectSoftwareAndBuilds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Engine",
                table: "ProjectPipeline",
                type: "text",
                nullable: false,
                defaultValue: "Recipe");

            migrationBuilder.CreateTable(
                name: "ProjectBuildAttempt",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RunId = table.Column<Guid>(type: "uuid", nullable: false),
                    Retry = table.Column<int>(type: "integer", nullable: false),
                    SourceDigest = table.Column<string>(type: "text", nullable: false),
                    Declaration = table.Column<string>(type: "text", nullable: false),
                    Status = table.Column<string>(type: "text", nullable: false),
                    Receipts = table.Column<string>(type: "text", nullable: false),
                    Diagnostic = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Revision = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProjectBuildAttempt", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ProjectSoftware",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkstreamId = table.Column<Guid>(type: "uuid", nullable: false),
                    Requester = table.Column<Guid>(type: "uuid", nullable: false),
                    OperationId = table.Column<Guid>(type: "uuid", nullable: true),
                    Identity = table.Column<string>(type: "text", nullable: false),
                    ItemJson = table.Column<string>(type: "text", nullable: false),
                    State = table.Column<string>(type: "text", nullable: false),
                    Reviewer = table.Column<Guid>(type: "uuid", nullable: true),
                    DecidedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    Reason = table.Column<string>(type: "text", nullable: true),
                    PolicyRevision = table.Column<long>(type: "bigint", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProjectSoftware", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ProjectSoftwarePolicy",
                columns: table => new
                {
                    WorkstreamId = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    InstallationId = table.Column<Guid>(type: "uuid", nullable: true),
                    Tools = table.Column<bool>(type: "boolean", nullable: false),
                    Libraries = table.Column<bool>(type: "boolean", nullable: false),
                    OwnRequests = table.Column<bool>(type: "boolean", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Revision = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProjectSoftwarePolicy", x => x.WorkstreamId);
                });

            migrationBuilder.CreateTable(
                name: "SoftwareAudit",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkstreamId = table.Column<Guid>(type: "uuid", nullable: false),
                    ActorId = table.Column<Guid>(type: "uuid", nullable: false),
                    SubjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    Snapshot = table.Column<string>(type: "text", nullable: false),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SoftwareAudit", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ProjectBuildAttempt_RunId_Retry",
                table: "ProjectBuildAttempt",
                columns: new[] { "RunId", "Retry" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProjectSoftware_OrganizationId_State_WorkstreamId",
                table: "ProjectSoftware",
                columns: new[] { "OrganizationId", "State", "WorkstreamId" });

            migrationBuilder.CreateIndex(
                name: "IX_ProjectSoftware_WorkstreamId_Identity",
                table: "ProjectSoftware",
                columns: new[] { "WorkstreamId", "Identity" },
                unique: true,
                filter: "\"State\" = 'Pending'");

            migrationBuilder.CreateIndex(
                name: "IX_SoftwareAudit_SubjectId_Revision",
                table: "SoftwareAudit",
                columns: new[] { "SubjectId", "Revision" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ProjectBuildAttempt");

            migrationBuilder.DropTable(
                name: "ProjectSoftware");

            migrationBuilder.DropTable(
                name: "ProjectSoftwarePolicy");

            migrationBuilder.DropTable(
                name: "SoftwareAudit");

            migrationBuilder.DropColumn(
                name: "Engine",
                table: "ProjectPipeline");
        }
    }
}
