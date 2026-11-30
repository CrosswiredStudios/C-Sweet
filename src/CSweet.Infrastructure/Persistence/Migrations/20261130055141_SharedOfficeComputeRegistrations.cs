using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CSweet.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SharedOfficeComputeRegistrations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            DropPlacementReference(migrationBuilder);
            migrationBuilder.DropUniqueConstraint(
                name: "AK_ComputeNodes_Id_OrganizationId",
                table: "ComputeNodes");

            migrationBuilder.DropPrimaryKey(
                name: "PK_ComputeNodes",
                table: "ComputeNodes");

            migrationBuilder.AddPrimaryKey(
                name: "PK_ComputeNodes",
                table: "ComputeNodes",
                columns: new[] { "Id", "OrganizationId" });

            RestorePlacementReference(migrationBuilder);
            migrationBuilder.CreateIndex(
                name: "IX_ComputeNodes_Id",
                table: "ComputeNodes",
                column: "Id",
                unique: true,
                filter: "\"ProviderId\" NOT IN ('office-hyperv', 'office-apple-virtualization')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            DropPlacementReference(migrationBuilder);
            migrationBuilder.DropPrimaryKey(
                name: "PK_ComputeNodes",
                table: "ComputeNodes");

            migrationBuilder.DropIndex(
                name: "IX_ComputeNodes_Id",
                table: "ComputeNodes");

            migrationBuilder.AddUniqueConstraint(
                name: "AK_ComputeNodes_Id_OrganizationId",
                table: "ComputeNodes",
                columns: new[] { "Id", "OrganizationId" });

            migrationBuilder.AddPrimaryKey(
                name: "PK_ComputeNodes",
                table: "ComputeNodes",
                column: "Id");
            RestorePlacementReference(migrationBuilder);
        }

        private const string PlacementForeignKey = "FK_ComputeTemplatePlacements_ComputeNodes_NodeId_OrganizationId";
        private static void DropPlacementReference(MigrationBuilder migrationBuilder) =>
            migrationBuilder.DropForeignKey(PlacementForeignKey, "ComputeTemplatePlacements");

        private static void RestorePlacementReference(MigrationBuilder migrationBuilder) =>
            migrationBuilder.AddForeignKey(name: PlacementForeignKey, table: "ComputeTemplatePlacements",
                columns: new[] { "NodeId", "OrganizationId" }, principalTable: "ComputeNodes",
                principalColumns: new[] { "Id", "OrganizationId" }, onDelete: ReferentialAction.Restrict);
    }
}
