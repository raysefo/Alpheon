using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Alpheon.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddBroadHoldoutBoundaryBudget : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "HoldoutBoundaryKey",
                table: "BacktestRuns",
                type: "nvarchar(256)",
                maxLength: 256,
                nullable: true);

            // Preserve the v2 trial budget when this policy is deployed over an existing database.
            // Historical configs predate the explicit provider field and were Binance-only.
            migrationBuilder.Sql(
                """
                UPDATE run
                SET run.HoldoutBoundaryKey = CONCAT(
                        UPPER(LTRIM(RTRIM(COALESCE(NULLIF(JSON_VALUE(valid.JsonValue, '$.provider'), ''), 'BINANCE')))), '|',
                        UPPER(LTRIM(RTRIM(JSON_VALUE(valid.JsonValue, '$.market_type')))), '|',
                        UPPER(LTRIM(RTRIM(JSON_VALUE(valid.JsonValue, '$.quote_asset')))), '|',
                        UPPER(LTRIM(RTRIM(JSON_VALUE(valid.JsonValue, '$.settlement_asset'))))),
                    run.HoldoutInstrumentSet = COALESCE(run.HoldoutInstrumentSet, universe.InstrumentSet)
                FROM BacktestRuns AS run
                INNER JOIN StrategyVersions AS version ON version.Id = run.StrategyVersionId
                CROSS APPLY (VALUES (
                    CASE WHEN ISJSON(version.CanonicalConfigJson) = 1
                         THEN version.CanonicalConfigJson ELSE N'{}' END
                )) AS valid(JsonValue)
                OUTER APPLY (
                    SELECT STRING_AGG(normalized.Symbol, ',') WITHIN GROUP (ORDER BY normalized.Symbol) AS InstrumentSet
                    FROM (
                        SELECT DISTINCT UPPER(LTRIM(RTRIM(CONVERT(nvarchar(4000), item.[value])))) AS Symbol
                        FROM OPENJSON(valid.JsonValue, '$.selected_instruments') AS item
                        WHERE item.[type] = 1
                          AND NULLIF(LTRIM(RTRIM(CONVERT(nvarchar(4000), item.[value]))), '') IS NOT NULL
                    ) AS normalized
                ) AS universe
                WHERE run.HoldoutPolicyVersion BETWEEN 1 AND 2
                  AND NULLIF(LTRIM(RTRIM(JSON_VALUE(valid.JsonValue, '$.market_type'))), '') IS NOT NULL
                  AND NULLIF(LTRIM(RTRIM(JSON_VALUE(valid.JsonValue, '$.quote_asset'))), '') IS NOT NULL
                  AND NULLIF(LTRIM(RTRIM(JSON_VALUE(valid.JsonValue, '$.settlement_asset'))), '') IS NOT NULL;
                """);

            migrationBuilder.CreateIndex(
                name: "IX_BacktestRuns_WorkspaceId_HoldoutBoundaryKey_State",
                table: "BacktestRuns",
                columns: new[] { "WorkspaceId", "HoldoutBoundaryKey", "State" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_BacktestRuns_WorkspaceId_HoldoutBoundaryKey_State",
                table: "BacktestRuns");

            migrationBuilder.DropColumn(
                name: "HoldoutBoundaryKey",
                table: "BacktestRuns");
        }
    }
}
