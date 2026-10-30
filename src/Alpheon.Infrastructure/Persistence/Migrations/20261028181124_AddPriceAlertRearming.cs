using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Alpheon.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPriceAlertRearming : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "RearmedFromId",
                table: "PriceAlerts",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_PriceAlerts_RearmedFromId",
                table: "PriceAlerts",
                column: "RearmedFromId",
                unique: true,
                filter: "[RearmedFromId] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_PriceAlerts_RearmedFromId",
                table: "PriceAlerts");

            migrationBuilder.DropColumn(
                name: "RearmedFromId",
                table: "PriceAlerts");
        }
    }
}
