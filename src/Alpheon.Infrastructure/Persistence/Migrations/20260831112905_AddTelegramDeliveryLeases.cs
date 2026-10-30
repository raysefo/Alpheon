using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Alpheon.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTelegramDeliveryLeases : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_TelegramDeliveries_State_NextAttemptAt",
                table: "TelegramDeliveries");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LeaseExpiresAt",
                table: "TelegramDeliveries",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ProcessingToken",
                table: "TelegramDeliveries",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_TelegramDeliveries_State_NextAttemptAt_LeaseExpiresAt",
                table: "TelegramDeliveries",
                columns: new[] { "State", "NextAttemptAt", "LeaseExpiresAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_TelegramDeliveries_State_NextAttemptAt_LeaseExpiresAt",
                table: "TelegramDeliveries");

            migrationBuilder.DropColumn(
                name: "LeaseExpiresAt",
                table: "TelegramDeliveries");

            migrationBuilder.DropColumn(
                name: "ProcessingToken",
                table: "TelegramDeliveries");

            migrationBuilder.CreateIndex(
                name: "IX_TelegramDeliveries_State_NextAttemptAt",
                table: "TelegramDeliveries",
                columns: new[] { "State", "NextAttemptAt" });
        }
    }
}
