using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CSweet.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddInferencePriceHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "EstimatedCostHighUsd",
                table: "AgentRunLogs",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "EstimatedCostLowUsd",
                table: "AgentRunLogs",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ModelPriceVersionId",
                table: "AgentRunLogs",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PricingProvider",
                table: "AgentRunLogs",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "PricingCaptured",
                table: "AgentRunLogs",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "ModelPriceRefreshes",
                columns: table => new
                {
                    Provider = table.Column<string>(type: "text", nullable: false),
                    CheckedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ModelPriceRefreshes", x => x.Provider);
                });

            migrationBuilder.CreateTable(
                name: "ModelPrices",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Provider = table.Column<string>(type: "text", nullable: false),
                    Model = table.Column<string>(type: "text", nullable: false),
                    ObservedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    TariffJson = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ModelPrices", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ModelPrices_Provider_Model_ObservedAt",
                table: "ModelPrices",
                columns: new[] { "Provider", "Model", "ObservedAt" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "PricingProvider", table: "AgentRunLogs");

            migrationBuilder.DropTable(
                name: "ModelPriceRefreshes");

            migrationBuilder.DropTable(
                name: "ModelPrices");

            migrationBuilder.DropColumn(
                name: "EstimatedCostHighUsd",
                table: "AgentRunLogs");

            migrationBuilder.DropColumn(
                name: "EstimatedCostLowUsd",
                table: "AgentRunLogs");

            migrationBuilder.DropColumn(
                name: "ModelPriceVersionId",
                table: "AgentRunLogs");

            migrationBuilder.DropColumn(
                name: "PricingCaptured",
                table: "AgentRunLogs");
        }
    }
}
