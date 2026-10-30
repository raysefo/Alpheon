using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Alpheon.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDailyLossHaltParameterDefinition : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                table: "ParameterDefinitions",
                columns: new[] { "Id", "AllowedValuesJson", "Category", "ConflictsWithJson", "CreatedAt", "DataType", "DefaultValueJson", "DeprecatedAt", "Description", "DisplayOrder", "ExposureTier", "Key", "Label", "MaximumValueJson", "MinimumValueJson", "Precision", "ReplacementKey", "RequiredPlanFeature", "RequiresBacktest", "RequiresJson", "RequiresPaperRestart", "SchemaVersion", "ServerValidatorKey", "StepValueJson", "Unit", "UpdatedAt", "VisibleWhenJson" },
                values: new object[] { new Guid("30000000-0000-0000-0000-000000000052"), null, "Risk", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 5, "24", null, "Günlük kayıp sınırı sonrasında yeni girişlerin duracağı süre.", 520, 2, "daily_loss_halt_hours", "Günlük durdurma süresi", "48", "12", null, null, 2, true, null, false, 1, null, "1", "saat", null, null });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000052"));
        }
    }
}
