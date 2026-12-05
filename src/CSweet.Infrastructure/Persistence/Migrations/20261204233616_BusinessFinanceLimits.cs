using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CSweet.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BusinessFinanceLimits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(name: "MonthlyLimitPerNewAgentUsd", table: "CoreOrganizations",
                type: "numeric", nullable: true);
            migrationBuilder.AddColumn<bool>(
                name: "MonthlyPurchaseAllowance",
                table: "Budgets",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "EmployeeId",
                table: "BudgetReservations",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ProviderInferenceLimits",
                columns: table => new
                {
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProviderId = table.Column<Guid>(type: "uuid", nullable: false),
                    MonthlyUsd = table.Column<decimal>(type: "numeric", nullable: true),
                    Revision = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProviderInferenceLimits", x => new { x.OrganizationId, x.ProviderId });
                    table.ForeignKey(
                        name: "FK_ProviderInferenceLimits_CoreOrganizations_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "CoreOrganizations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "MonthlyLimitPerNewAgentUsd", table: "CoreOrganizations");
            migrationBuilder.DropTable(
                name: "ProviderInferenceLimits");

            migrationBuilder.DropColumn(
                name: "MonthlyPurchaseAllowance",
                table: "Budgets");

            migrationBuilder.DropColumn(
                name: "EmployeeId",
                table: "BudgetReservations");
        }
    }
}
