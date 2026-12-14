using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CSweet.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PipelineTransfer : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "TransferAttempt",
                table: "QualityReservation",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Transferred",
                table: "QualityReservation",
                type: "integer",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "TransferAttempt",
                table: "QualityReservation");

            migrationBuilder.DropColumn(
                name: "Transferred",
                table: "QualityReservation");
        }
    }
}
