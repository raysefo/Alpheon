using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Alpheon.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDistributedMarketPreviewCache : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "MarketPreviewCacheEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CacheKeyHash = table.Column<string>(type: "nchar(64)", fixedLength: true, maxLength: 64, nullable: false),
                    PayloadJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    PayloadHash = table.Column<string>(type: "nchar(64)", fixedLength: true, maxLength: 64, nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketPreviewCacheEntries", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketPreviewRequestWindows",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WorkspaceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserKeyHash = table.Column<string>(type: "nchar(64)", fixedLength: true, maxLength: 64, nullable: false),
                    WindowStartedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    RequestCount = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketPreviewRequestWindows", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_MarketPreviewCacheEntries_CacheKeyHash",
                table: "MarketPreviewCacheEntries",
                column: "CacheKeyHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MarketPreviewCacheEntries_ExpiresAt",
                table: "MarketPreviewCacheEntries",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_MarketPreviewRequestWindows_WindowStartedAt",
                table: "MarketPreviewRequestWindows",
                column: "WindowStartedAt");

            migrationBuilder.CreateIndex(
                name: "IX_MarketPreviewRequestWindows_WorkspaceId_UserKeyHash",
                table: "MarketPreviewRequestWindows",
                columns: new[] { "WorkspaceId", "UserKeyHash" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MarketPreviewCacheEntries");

            migrationBuilder.DropTable(
                name: "MarketPreviewRequestWindows");
        }
    }
}
