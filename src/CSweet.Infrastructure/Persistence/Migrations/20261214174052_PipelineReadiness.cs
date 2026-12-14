using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CSweet.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PipelineReadiness : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AssessmentFingerprint",
                table: "ProjectEnvironments",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "AssessmentId",
                table: "ProjectEnvironments",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "AssessmentInstallationId",
                table: "ProjectEnvironments",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "AssessmentPlanId",
                table: "ProjectEnvironments",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "AssessmentRepositoryId",
                table: "ProjectEnvironments",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "AssessmentWorkId",
                table: "ProjectEnvironments",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReadinessAction",
                table: "ProjectEnvironments",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReadinessStatus",
                table: "ProjectEnvironments",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ResolverId",
                table: "ProjectEnvironments",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AssessmentFingerprint",
                table: "ProjectEnvironments");

            migrationBuilder.DropColumn(
                name: "AssessmentId",
                table: "ProjectEnvironments");

            migrationBuilder.DropColumn(
                name: "AssessmentInstallationId",
                table: "ProjectEnvironments");

            migrationBuilder.DropColumn(
                name: "AssessmentPlanId",
                table: "ProjectEnvironments");

            migrationBuilder.DropColumn(
                name: "AssessmentRepositoryId",
                table: "ProjectEnvironments");

            migrationBuilder.DropColumn(
                name: "AssessmentWorkId",
                table: "ProjectEnvironments");

            migrationBuilder.DropColumn(
                name: "ReadinessAction",
                table: "ProjectEnvironments");

            migrationBuilder.DropColumn(
                name: "ReadinessStatus",
                table: "ProjectEnvironments");

            migrationBuilder.DropColumn(
                name: "ResolverId",
                table: "ProjectEnvironments");
        }
    }
}
