using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Alpheon.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTestnetAccountCleanEvidenceWindow : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "CleanEvidenceStartedAt",
                table: "TestnetAccountCheckpoints",
                type: "datetimeoffset",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CleanEvidenceStartedAt",
                table: "TestnetAccountCheckpoints");
        }
    }
}
