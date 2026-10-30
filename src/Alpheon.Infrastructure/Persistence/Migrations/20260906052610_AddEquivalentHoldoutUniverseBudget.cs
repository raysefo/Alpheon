using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Alpheon.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddEquivalentHoldoutUniverseBudget : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "HoldoutInstrumentSet",
                table: "BacktestRuns",
                type: "nvarchar(4000)",
                maxLength: 4000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "HoldoutScopeHash",
                table: "BacktestRuns",
                type: "nchar(64)",
                fixedLength: true,
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_BacktestRuns_WorkspaceId_HoldoutScopeHash_State",
                table: "BacktestRuns",
                columns: new[] { "WorkspaceId", "HoldoutScopeHash", "State" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_BacktestRuns_WorkspaceId_HoldoutScopeHash_State",
                table: "BacktestRuns");

            migrationBuilder.DropColumn(
                name: "HoldoutInstrumentSet",
                table: "BacktestRuns");

            migrationBuilder.DropColumn(
                name: "HoldoutScopeHash",
                table: "BacktestRuns");
        }
    }
}
