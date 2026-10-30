using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Alpheon.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddMarketPreviewFetchLease : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "PayloadJson",
                table: "MarketPreviewCacheEntries",
                type: "nvarchar(max)",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "nvarchar(max)");

            migrationBuilder.AlterColumn<string>(
                name: "PayloadHash",
                table: "MarketPreviewCacheEntries",
                type: "nchar(64)",
                fixedLength: true,
                maxLength: 64,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "nchar(64)",
                oldFixedLength: true,
                oldMaxLength: 64);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "FetchLeaseExpiresAt",
                table: "MarketPreviewCacheEntries",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FetchLeaseTokenHash",
                table: "MarketPreviewCacheEntries",
                type: "nchar(64)",
                fixedLength: true,
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_MarketPreviewCacheEntries_FetchLeaseExpiresAt",
                table: "MarketPreviewCacheEntries",
                column: "FetchLeaseExpiresAt");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_MarketPreviewCacheEntries_FetchLeaseExpiresAt",
                table: "MarketPreviewCacheEntries");

            migrationBuilder.DropColumn(
                name: "FetchLeaseExpiresAt",
                table: "MarketPreviewCacheEntries");

            migrationBuilder.DropColumn(
                name: "FetchLeaseTokenHash",
                table: "MarketPreviewCacheEntries");

            migrationBuilder.AlterColumn<string>(
                name: "PayloadJson",
                table: "MarketPreviewCacheEntries",
                type: "nvarchar(max)",
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "nvarchar(max)",
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "PayloadHash",
                table: "MarketPreviewCacheEntries",
                type: "nchar(64)",
                fixedLength: true,
                maxLength: 64,
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "nchar(64)",
                oldFixedLength: true,
                oldMaxLength: 64,
                oldNullable: true);
        }
    }
}
