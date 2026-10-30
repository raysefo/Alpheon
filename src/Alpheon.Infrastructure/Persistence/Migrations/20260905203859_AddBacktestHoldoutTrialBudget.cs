using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Alpheon.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddBacktestHoldoutTrialBudget : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "HoldoutCohortHash",
                table: "BacktestRuns",
                type: "nchar(64)",
                fixedLength: true,
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "HoldoutPolicyVersion",
                table: "BacktestRuns",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateIndex(
                name: "IX_BacktestRuns_WorkspaceId_HoldoutCohortHash_State",
                table: "BacktestRuns",
                columns: new[] { "WorkspaceId", "HoldoutCohortHash", "State" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_BacktestRuns_WorkspaceId_HoldoutCohortHash_State",
                table: "BacktestRuns");

            migrationBuilder.DropColumn(
                name: "HoldoutCohortHash",
                table: "BacktestRuns");

            migrationBuilder.DropColumn(
                name: "HoldoutPolicyVersion",
                table: "BacktestRuns");
        }
    }
}
