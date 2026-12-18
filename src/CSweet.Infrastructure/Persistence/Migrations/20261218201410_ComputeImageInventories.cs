using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CSweet.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ComputeImageInventories : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SoftwareInventoryJson",
                table: "DeliveryBuilds",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ComputeImageInventory",
                columns: table => new
                {
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ImageDigest = table.Column<string>(type: "character varying(71)", maxLength: 71, nullable: false),
                    ItemsJson = table.Column<string>(type: "text", nullable: false),
                    RegisteredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ComputeImageInventory", x => new { x.OrganizationId, x.ImageDigest });
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SoftwareInventoryJson",
                table: "DeliveryBuilds");

            migrationBuilder.DropTable(
                name: "ComputeImageInventory");
        }
    }
}
