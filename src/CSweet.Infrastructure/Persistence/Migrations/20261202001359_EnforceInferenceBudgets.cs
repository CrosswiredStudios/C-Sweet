using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CSweet.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EnforceInferenceBudgets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "InferenceBudgetRevision",
                table: "Workstreams",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<decimal>(
                name: "InferenceBudgetUsd",
                table: "Workstreams",
                type: "numeric",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<bool>(
                name: "GenerationDeferred",
                table: "ModelCapabilityTests",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<long>(
                name: "InferenceBudgetRevision",
                table: "CoreOrganizations",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<decimal>(
                name: "InferenceBudgetUsd",
                table: "CoreOrganizations",
                type: "numeric",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<int>(
                name: "BudgetInterruptionCount",
                table: "AgentWorkItems",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<decimal>(
                name: "BudgetWaitMaximumUsd",
                table: "AgentWorkItems",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "BudgetWaitProjectId",
                table: "AgentWorkItems",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "BudgetWaitStartedAt",
                table: "AgentWorkItems",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "InferenceBudgetProposals",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: true),
                    PreviousUsd = table.Column<decimal>(type: "numeric", nullable: false),
                    ProposedUsd = table.Column<decimal>(type: "numeric", nullable: false),
                    ExpectedRevision = table.Column<long>(type: "bigint", nullable: false),
                    Reason = table.Column<string>(type: "text", nullable: false),
                    ProposedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    ProposedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    DecidedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    DecidedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Status = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InferenceBudgetProposals", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "InferenceSpends",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: true),
                    RunLogId = table.Column<Guid>(type: "uuid", nullable: false),
                    Attempt = table.Column<int>(type: "integer", nullable: false),
                    PriceVersionId = table.Column<Guid>(type: "uuid", nullable: false),
                    MaximumUsd = table.Column<decimal>(type: "numeric", nullable: false),
                    SettledUsd = table.Column<decimal>(type: "numeric", nullable: true),
                    ContractMatchesTariff = table.Column<bool>(type: "boolean", nullable: false),
                    ReservedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InferenceSpends", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_InferenceBudgetProposals_OrganizationId_Status",
                table: "InferenceBudgetProposals",
                columns: new[] { "OrganizationId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_InferenceSpends_OrganizationId_ProjectId",
                table: "InferenceSpends",
                columns: new[] { "OrganizationId", "ProjectId" });

            migrationBuilder.CreateIndex(
                name: "IX_InferenceSpends_RunLogId_Attempt",
                table: "InferenceSpends",
                columns: new[] { "RunLogId", "Attempt" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "InferenceBudgetProposals");

            migrationBuilder.DropTable(
                name: "InferenceSpends");

            migrationBuilder.DropColumn(
                name: "InferenceBudgetRevision",
                table: "Workstreams");

            migrationBuilder.DropColumn(
                name: "InferenceBudgetUsd",
                table: "Workstreams");

            migrationBuilder.DropColumn(
                name: "GenerationDeferred",
                table: "ModelCapabilityTests");

            migrationBuilder.DropColumn(
                name: "InferenceBudgetRevision",
                table: "CoreOrganizations");

            migrationBuilder.DropColumn(
                name: "InferenceBudgetUsd",
                table: "CoreOrganizations");

            migrationBuilder.DropColumn(
                name: "BudgetInterruptionCount",
                table: "AgentWorkItems");

            migrationBuilder.DropColumn(
                name: "BudgetWaitMaximumUsd",
                table: "AgentWorkItems");

            migrationBuilder.DropColumn(
                name: "BudgetWaitProjectId",
                table: "AgentWorkItems");

            migrationBuilder.DropColumn(
                name: "BudgetWaitStartedAt",
                table: "AgentWorkItems");
        }
    }
}
