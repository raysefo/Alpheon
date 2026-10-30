using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Alpheon.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AlignQuoteDenominatedParameterBounds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.UpdateData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000014"),
                columns: new[] { "Description", "ExposureTier", "Label", "MinimumValueJson", "RequiredPlanFeature", "StepValueJson" },
                values: new object[] { "Son 20 sinyal mumunun kotasyon varlığı cinsinden ortalama hacim eşiği; otomatik kur dönüşümü değildir.", 1, "Asgari ortalama mum hacmi", "0.00000001", 1, "0.00000001" });

            migrationBuilder.UpdateData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000019"),
                columns: new[] { "MinimumValueJson", "StepValueJson" },
                values: new object[] { "0.00000001", "0.00000001" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.UpdateData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000014"),
                columns: new[] { "Description", "ExposureTier", "Label", "MinimumValueJson", "RequiredPlanFeature", "StepValueJson" },
                values: new object[] { "Likidite filtresinin günlük hacim tabanı.", 2, "Asgari kotasyon hacmi", "100000", 2, "100000" });

            migrationBuilder.UpdateData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000019"),
                columns: new[] { "MinimumValueJson", "StepValueJson" },
                values: new object[] { "100", "100" });
        }
    }
}
