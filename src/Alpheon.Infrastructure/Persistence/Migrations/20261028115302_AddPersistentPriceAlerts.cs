using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Alpheon.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPersistentPriceAlerts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "RecipientConfirmedAt",
                table: "TelegramDeliveries",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "RecipientConnectionId",
                table: "TelegramDeliveries",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RecipientUserId",
                table: "TelegramDeliveries",
                type: "nvarchar(450)",
                maxLength: 450,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "PriceAlerts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    Symbol = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    Price = table.Column<decimal>(type: "decimal(28,8)", precision: 28, scale: 8, nullable: false),
                    TickSize = table.Column<decimal>(type: "decimal(18,8)", precision: 18, scale: 8, nullable: false),
                    Direction = table.Column<int>(type: "int", nullable: false),
                    State = table.Column<int>(type: "int", nullable: false),
                    TelegramRequested = table.Column<bool>(type: "bit", nullable: false),
                    TelegramConnectionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    TelegramConfirmedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    TriggeredAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ObservedPrice = table.Column<decimal>(type: "decimal(28,8)", precision: 28, scale: 8, nullable: true),
                    SourceTradeId = table.Column<long>(type: "bigint", nullable: true),
                    SourceTime = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ReadAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    TelegramQueueCompletedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    TelegramDeliveryId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    TelegramErrorCode = table.Column<string>(type: "nvarchar(96)", maxLength: 96, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PriceAlerts", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PriceAlerts_State_Symbol",
                table: "PriceAlerts",
                columns: new[] { "State", "Symbol" });

            migrationBuilder.CreateIndex(
                name: "IX_PriceAlerts_TelegramRequested_TelegramQueueCompletedAt_TriggeredAt",
                table: "PriceAlerts",
                columns: new[] { "TelegramRequested", "TelegramQueueCompletedAt", "TriggeredAt" });

            migrationBuilder.CreateIndex(
                name: "IX_PriceAlerts_WorkspaceId_UserId_State_CreatedAt",
                table: "PriceAlerts",
                columns: new[] { "WorkspaceId", "UserId", "State", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PriceAlerts");

            migrationBuilder.DropColumn(
                name: "RecipientConfirmedAt",
                table: "TelegramDeliveries");

            migrationBuilder.DropColumn(
                name: "RecipientConnectionId",
                table: "TelegramDeliveries");

            migrationBuilder.DropColumn(
                name: "RecipientUserId",
                table: "TelegramDeliveries");
        }
    }
}
