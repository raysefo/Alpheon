using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Alpheon.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTestnetFuturesFundingEvidence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "FundingCursorAt",
                table: "TestnetAccountCheckpoints",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FundingEvidenceHash",
                table: "TestnetAccountCheckpoints",
                type: "nchar(64)",
                fixedLength: true,
                maxLength: 64,
                nullable: false,
                defaultValue: "4f53cda18c2baa0c0354bb5f9a3ecbe5ed12ab4d8e11ba873c2f11161202b945");

            migrationBuilder.AddColumn<string>(
                name: "FundingEvidenceJson",
                table: "TestnetAccountCheckpoints",
                type: "nvarchar(max)",
                nullable: false,
                defaultValue: "[]");

            migrationBuilder.Sql("""
                UPDATE [TestnetAccountCheckpoints]
                SET [FundingCursorAt] = [CapturedAt]
                WHERE [FundingCursorAt] IS NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "FundingCursorAt",
                table: "TestnetAccountCheckpoints");

            migrationBuilder.DropColumn(
                name: "FundingEvidenceHash",
                table: "TestnetAccountCheckpoints");

            migrationBuilder.DropColumn(
                name: "FundingEvidenceJson",
                table: "TestnetAccountCheckpoints");
        }
    }
}
