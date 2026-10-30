using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Alpheon.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddStrategyDenylistParameter : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                table: "ParameterDefinitions",
                columns: new[] { "Id", "AllowedValuesJson", "Category", "ConflictsWithJson", "CreatedAt", "DataType", "DefaultValueJson", "DeprecatedAt", "Description", "DisplayOrder", "ExposureTier", "Key", "Label", "MaximumValueJson", "MinimumValueJson", "Precision", "ReplacementKey", "RequiredPlanFeature", "RequiresBacktest", "RequiresJson", "RequiresPaperRestart", "SchemaVersion", "ServerValidatorKey", "StepValueJson", "Unit", "UpdatedAt", "VisibleWhenJson" },
                values: new object[] { new Guid("30000000-0000-0000-0000-000000000051"), null, "Evren", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 6, "[]", null, "Seçili snapshot içinde hiçbir koşulda işlem yapılmayacak çiftler.", 510, 1, "excluded_instruments", "Denylist", null, null, null, null, 1, true, null, false, 1, null, null, null, null, null });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000051"));
        }
    }
}
