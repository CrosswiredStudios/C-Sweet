using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CSweet.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ReviewInferenceCharges : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "SettledAt",
                table: "InferenceSpends",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SettlementCachedTokens",
                table: "InferenceSpends",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "SettlementInputTokens",
                table: "InferenceSpends",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "SettlementOutputTokens",
                table: "InferenceSpends",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SettlementReasoningTokens",
                table: "InferenceSpends",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SettlementSource",
                table: "InferenceSpends",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "InferenceChargeCorrections",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    SpendId = table.Column<Guid>(type: "uuid", nullable: false),
                    PreviousSettledUsd = table.Column<decimal>(type: "numeric", nullable: true),
                    ChargeUsd = table.Column<decimal>(type: "numeric", nullable: false),
                    Evidence = table.Column<string>(type: "text", nullable: false),
                    ProposedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    ProposedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    DecidedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    DecidedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InferenceChargeCorrections", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InferenceChargeCorrections_InferenceSpends_SpendId",
                        column: x => x.SpendId,
                        principalTable: "InferenceSpends",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InferenceSupplierReceipts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProviderProfileId = table.Column<Guid>(type: "uuid", nullable: false),
                    SupplierReference = table.Column<string>(type: "text", nullable: false),
                    InputTokens = table.Column<long>(type: "bigint", nullable: false),
                    OutputTokens = table.Column<long>(type: "bigint", nullable: false),
                    CachedTokens = table.Column<int>(type: "integer", nullable: true),
                    ReasoningTokens = table.Column<int>(type: "integer", nullable: true),
                    ReceivedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ExactUsd = table.Column<decimal>(type: "numeric", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InferenceSupplierReceipts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InferenceSupplierReceipts_InferenceSpends_Id",
                        column: x => x.Id,
                        principalTable: "InferenceSpends",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_InferenceSpends_OrganizationId_ReservedAt_Id",
                table: "InferenceSpends",
                columns: new[] { "OrganizationId", "ReservedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_InferenceChargeCorrections_OrganizationId_SpendId_Status",
                table: "InferenceChargeCorrections",
                columns: new[] { "OrganizationId", "SpendId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_InferenceChargeCorrections_SpendId",
                table: "InferenceChargeCorrections",
                column: "SpendId");

            migrationBuilder.CreateIndex(
                name: "IX_InferenceSupplierReceipts_OrganizationId_ProviderProfileId_~",
                table: "InferenceSupplierReceipts",
                columns: new[] { "OrganizationId", "ProviderProfileId", "SupplierReference" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "InferenceChargeCorrections");

            migrationBuilder.DropTable(
                name: "InferenceSupplierReceipts");

            migrationBuilder.DropIndex(
                name: "IX_InferenceSpends_OrganizationId_ReservedAt_Id",
                table: "InferenceSpends");

            migrationBuilder.DropColumn(
                name: "SettledAt",
                table: "InferenceSpends");

            migrationBuilder.DropColumn(
                name: "SettlementCachedTokens",
                table: "InferenceSpends");

            migrationBuilder.DropColumn(
                name: "SettlementInputTokens",
                table: "InferenceSpends");

            migrationBuilder.DropColumn(
                name: "SettlementOutputTokens",
                table: "InferenceSpends");

            migrationBuilder.DropColumn(
                name: "SettlementReasoningTokens",
                table: "InferenceSpends");

            migrationBuilder.DropColumn(
                name: "SettlementSource",
                table: "InferenceSpends");
        }
    }
}
