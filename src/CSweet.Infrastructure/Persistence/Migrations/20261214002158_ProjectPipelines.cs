using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CSweet.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ProjectPipelines : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PipelineRun",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PipelineId = table.Column<Guid>(type: "uuid", nullable: false),
                    RepositoryId = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkstreamId = table.Column<Guid>(type: "uuid", nullable: false),
                    CommitSha = table.Column<string>(type: "text", nullable: false),
                    Trigger = table.Column<string>(type: "text", nullable: false),
                    TriggerId = table.Column<Guid>(type: "uuid", nullable: false),
                    DeployDevelopment = table.Column<bool>(type: "boolean", nullable: false),
                    Status = table.Column<string>(type: "text", nullable: false),
                    BuildId = table.Column<Guid>(type: "uuid", nullable: true),
                    Diagnostic = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    DueAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    Failures = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PipelineRun", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PipelineSite",
                columns: table => new
                {
                    BuildId = table.Column<Guid>(type: "uuid", nullable: false),
                    Sha256 = table.Column<string>(type: "text", nullable: false),
                    Content = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PipelineSite", x => x.BuildId);
                });

            migrationBuilder.CreateTable(
                name: "ProjectEnvironments",
                columns: table => new
                {
                    WorkstreamId = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    DevelopmentRunId = table.Column<Guid>(type: "uuid", nullable: true),
                    DevelopmentGeneration = table.Column<long>(type: "bigint", nullable: false),
                    QualityRunId = table.Column<Guid>(type: "uuid", nullable: true),
                    QualityGeneration = table.Column<long>(type: "bigint", nullable: false),
                    ReservationId = table.Column<Guid>(type: "uuid", nullable: true),
                    Revision = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProjectEnvironments", x => x.WorkstreamId);
                });

            migrationBuilder.CreateTable(
                name: "ProjectPipeline",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkstreamId = table.Column<Guid>(type: "uuid", nullable: false),
                    RepositoryId = table.Column<Guid>(type: "uuid", nullable: false),
                    InstallationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ActorId = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    Specification = table.Column<string>(type: "text", nullable: false),
                    WebRoot = table.Column<string>(type: "text", nullable: true),
                    Status = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ApprovedBy = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProjectPipeline", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "QualityReservation",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkstreamId = table.Column<Guid>(type: "uuid", nullable: false),
                    StageId = table.Column<Guid>(type: "uuid", nullable: false),
                    InstallationId = table.Column<Guid>(type: "uuid", nullable: false),
                    RunId = table.Column<Guid>(type: "uuid", nullable: false),
                    Digest = table.Column<string>(type: "text", nullable: false),
                    Status = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Generation = table.Column<long>(type: "bigint", nullable: false),
                    DownloadedByAttempt = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QualityReservation", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PipelineRun_PipelineId_TriggerId_CommitSha",
                table: "PipelineRun",
                columns: new[] { "PipelineId", "TriggerId", "CommitSha" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PipelineRun_Status_DueAt",
                table: "PipelineRun",
                columns: new[] { "Status", "DueAt" });

            migrationBuilder.CreateIndex(
                name: "IX_PipelineRun_WorkstreamId_CreatedAt",
                table: "PipelineRun",
                columns: new[] { "WorkstreamId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ProjectPipeline_WorkstreamId",
                table: "ProjectPipeline",
                column: "WorkstreamId",
                unique: true,
                filter: "\"Status\" = 'Active'");

            migrationBuilder.CreateIndex(
                name: "IX_ProjectPipeline_WorkstreamId_Revision",
                table: "ProjectPipeline",
                columns: new[] { "WorkstreamId", "Revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_QualityReservation_StageId_Digest_InstallationId",
                table: "QualityReservation",
                columns: new[] { "StageId", "Digest", "InstallationId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_QualityReservation_WorkstreamId_Status_CreatedAt",
                table: "QualityReservation",
                columns: new[] { "WorkstreamId", "Status", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PipelineRun");

            migrationBuilder.DropTable(
                name: "PipelineSite");

            migrationBuilder.DropTable(
                name: "ProjectEnvironments");

            migrationBuilder.DropTable(
                name: "ProjectPipeline");

            migrationBuilder.DropTable(
                name: "QualityReservation");
        }
    }
}
