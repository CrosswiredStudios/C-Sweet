using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CSweet.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class FirstSpendDecisions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "InferenceBudgetEndsAt",
                table: "Workstreams",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "OneTimeDecisionId",
                table: "InferenceSpends",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "InferenceBudgetEndsAt",
                table: "CoreOrganizations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BudgetWaitRequestHash",
                table: "AgentWorkItems",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "InferenceRequestDecisions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    OriginalReceiptId = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkId = table.Column<Guid>(type: "uuid", nullable: false),
                    Interruption = table.Column<int>(type: "integer", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uuid", nullable: true),
                    EmployeeId = table.Column<Guid>(type: "uuid", nullable: false),
                    InstallationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProviderId = table.Column<Guid>(type: "uuid", nullable: false),
                    Model = table.Column<string>(type: "text", nullable: false),
                    AccountIdentity = table.Column<string>(type: "text", nullable: false),
                    RequestHash = table.Column<string>(type: "text", nullable: true),
                    ReviewKey = table.Column<string>(type: "text", nullable: false),
                    Mode = table.Column<string>(type: "text", nullable: false),
                    MaximumUsd = table.Column<decimal>(type: "numeric", nullable: true),
                    PriceVersionId = table.Column<Guid>(type: "uuid", nullable: true),
                    LocalProviderId = table.Column<Guid>(type: "uuid", nullable: true),
                    LocalIdentity = table.Column<string>(type: "text", nullable: true),
                    BusinessUsd = table.Column<decimal>(type: "numeric", nullable: true),
                    ProjectUsd = table.Column<decimal>(type: "numeric", nullable: true),
                    ReviewedTermsJson = table.Column<string>(type: "text", nullable: false),
                    ApprovedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    ApprovedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ClaimedByReceiptId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InferenceRequestDecisions", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_InferenceSpends_OneTimeDecisionId",
                table: "InferenceSpends",
                column: "OneTimeDecisionId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InferenceRequestDecisions_OrganizationId_WorkId_Interruption",
                table: "InferenceRequestDecisions",
                columns: new[] { "OrganizationId", "WorkId", "Interruption" });

            migrationBuilder.AddForeignKey(
                name: "FK_InferenceSpends_InferenceRequestDecisions_OneTimeDecisionId",
                table: "InferenceSpends",
                column: "OneTimeDecisionId",
                principalTable: "InferenceRequestDecisions",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_InferenceSpends_InferenceRequestDecisions_OneTimeDecisionId",
                table: "InferenceSpends");

            migrationBuilder.DropTable(
                name: "InferenceRequestDecisions");

            migrationBuilder.DropIndex(
                name: "IX_InferenceSpends_OneTimeDecisionId",
                table: "InferenceSpends");

            migrationBuilder.DropColumn(
                name: "InferenceBudgetEndsAt",
                table: "Workstreams");

            migrationBuilder.DropColumn(
                name: "OneTimeDecisionId",
                table: "InferenceSpends");

            migrationBuilder.DropColumn(
                name: "InferenceBudgetEndsAt",
                table: "CoreOrganizations");

            migrationBuilder.DropColumn(
                name: "BudgetWaitRequestHash",
                table: "AgentWorkItems");
        }
    }
}
