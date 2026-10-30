using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Alpheon.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddEquivalentHoldoutWindowBudget : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "HoldoutFamilyHash",
                table: "BacktestRuns",
                type: "nchar(64)",
                fixedLength: true,
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_BacktestRuns_WorkspaceId_HoldoutFamilyHash_State",
                table: "BacktestRuns",
                columns: new[] { "WorkspaceId", "HoldoutFamilyHash", "State" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_BacktestRuns_WorkspaceId_HoldoutFamilyHash_State",
                table: "BacktestRuns");

            migrationBuilder.DropColumn(
                name: "HoldoutFamilyHash",
                table: "BacktestRuns");
        }
    }
}
