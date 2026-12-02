using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CSweet.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MonthlyBudgetsAndLocalFallback : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(name: "EmployeeId", table: "InferenceSpends", type: "uuid", nullable: true);
            migrationBuilder.Sql("""
                UPDATE "InferenceSpends" s SET "EmployeeId" = r."EmployeeId"
                FROM "AgentRunLogs" r
                WHERE s."RunLogId" = r."Id" AND s."OrganizationId" = r."OrganizationId" AND r."EmployeeId" IS NOT NULL
                """);
            migrationBuilder.AddColumn<bool>(
                name: "InferenceBudgetMonthly",
                table: "Workstreams",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "InferenceWarningPercent",
                table: "Workstreams",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "EmployeeId",
                table: "InferenceBudgetProposals",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Monthly",
                table: "InferenceBudgetProposals",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "WarningPercent",
                table: "InferenceBudgetProposals",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "InferenceBudgetMonthly",
                table: "CoreOrganizationUsers",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<long>(
                name: "InferenceBudgetRevision",
                table: "CoreOrganizationUsers",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<decimal>(
                name: "InferenceBudgetUsd",
                table: "CoreOrganizationUsers",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "InferenceWarningPercent",
                table: "CoreOrganizationUsers",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "InferenceBudgetMonthly",
                table: "CoreOrganizations",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "InferenceWarningPercent",
                table: "CoreOrganizations",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "BudgetWaitEmployeeId",
                table: "AgentWorkItems",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "BudgetWaitModelRequirements",
                table: "AgentWorkItems",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "BudgetWaitReceiptId",
                table: "AgentWorkItems",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "FallbackFromReceiptId",
                table: "AgentRunLogs",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "FallbackPreferenceId",
                table: "AgentRunLogs",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "InferenceFallbackPreferences",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    EmployeeId = table.Column<Guid>(type: "uuid", nullable: true),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    Mode = table.Column<string>(type: "text", nullable: false),
                    ProviderId = table.Column<Guid>(type: "uuid", nullable: true),
                    ProviderFingerprint = table.Column<string>(type: "text", nullable: true),
                    NotifyOnSwitch = table.Column<bool>(type: "boolean", nullable: false),
                    ApprovedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    ApprovedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InferenceFallbackPreferences", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_InferenceFallbackPreferences_OrganizationId_EmployeeId_Revi~",
                table: "InferenceFallbackPreferences",
                columns: new[] { "OrganizationId", "EmployeeId", "Revision" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "EmployeeId", table: "InferenceSpends");
            migrationBuilder.DropTable(
                name: "InferenceFallbackPreferences");

            migrationBuilder.DropColumn(
                name: "InferenceBudgetMonthly",
                table: "Workstreams");

            migrationBuilder.DropColumn(
                name: "InferenceWarningPercent",
                table: "Workstreams");

            migrationBuilder.DropColumn(
                name: "EmployeeId",
                table: "InferenceBudgetProposals");

            migrationBuilder.DropColumn(
                name: "Monthly",
                table: "InferenceBudgetProposals");

            migrationBuilder.DropColumn(
                name: "WarningPercent",
                table: "InferenceBudgetProposals");

            migrationBuilder.DropColumn(
                name: "InferenceBudgetMonthly",
                table: "CoreOrganizationUsers");

            migrationBuilder.DropColumn(
                name: "InferenceBudgetRevision",
                table: "CoreOrganizationUsers");

            migrationBuilder.DropColumn(
                name: "InferenceBudgetUsd",
                table: "CoreOrganizationUsers");

            migrationBuilder.DropColumn(
                name: "InferenceWarningPercent",
                table: "CoreOrganizationUsers");

            migrationBuilder.DropColumn(
                name: "InferenceBudgetMonthly",
                table: "CoreOrganizations");

            migrationBuilder.DropColumn(
                name: "InferenceWarningPercent",
                table: "CoreOrganizations");

            migrationBuilder.DropColumn(
                name: "BudgetWaitEmployeeId",
                table: "AgentWorkItems");

            migrationBuilder.DropColumn(
                name: "BudgetWaitModelRequirements",
                table: "AgentWorkItems");

            migrationBuilder.DropColumn(
                name: "BudgetWaitReceiptId",
                table: "AgentWorkItems");

            migrationBuilder.DropColumn(
                name: "FallbackFromReceiptId",
                table: "AgentRunLogs");

            migrationBuilder.DropColumn(
                name: "FallbackPreferenceId",
                table: "AgentRunLogs");
        }
    }
}
