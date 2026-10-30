using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Alpheon.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTestnetFillCommissionEvidence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "EvidenceMismatchCount",
                table: "TestnetReconciliationRuns",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "CommissionSummaryJson",
                table: "TestnetOrderIntents",
                type: "nvarchar(4000)",
                maxLength: 4000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FillEvidenceHash",
                table: "TestnetOrderIntents",
                type: "nchar(64)",
                fixedLength: true,
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FillEvidenceJson",
                table: "TestnetOrderIntents",
                type: "nvarchar(max)",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "EvidenceMismatchCount",
                table: "TestnetReconciliationRuns");

            migrationBuilder.DropColumn(
                name: "CommissionSummaryJson",
                table: "TestnetOrderIntents");

            migrationBuilder.DropColumn(
                name: "FillEvidenceHash",
                table: "TestnetOrderIntents");

            migrationBuilder.DropColumn(
                name: "FillEvidenceJson",
                table: "TestnetOrderIntents");
        }
    }
}
