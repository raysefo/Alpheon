using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Alpheon.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SeedStrategyParameterDefinitions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                table: "ParameterDefinitions",
                columns: new[] { "Id", "AllowedValuesJson", "Category", "ConflictsWithJson", "CreatedAt", "DataType", "DefaultValueJson", "DeprecatedAt", "Description", "DisplayOrder", "ExposureTier", "Key", "Label", "MaximumValueJson", "MinimumValueJson", "Precision", "ReplacementKey", "RequiredPlanFeature", "RequiresBacktest", "RequiresJson", "RequiresPaperRestart", "SchemaVersion", "ServerValidatorKey", "StepValueJson", "Unit", "UpdatedAt", "VisibleWhenJson" },
                values: new object[,]
                {
                    { new Guid("30000000-0000-0000-0000-000000000001"), null, "Evren", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 6, "[\"BTC/TRY\",\"ETH/USDC\"]", null, "Baz ve kotasyon varlıkları; USDT zorunlu değildir.", 10, 1, "selected_instruments", "İşlem çiftleri", null, null, null, null, 1, true, null, true, 1, null, null, null, null, null },
                    { new Guid("30000000-0000-0000-0000-000000000002"), "[\"15m\",\"1h\",\"4h\",\"1d\"]", "Zaman", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 4, "\"1h\"", null, "Giriş kararının üretildiği kapanmış mum aralığı.", 20, 1, "signal_timeframe", "Sinyal zaman dilimi", null, null, null, null, 1, true, null, true, 1, null, null, null, null, null },
                    { new Guid("30000000-0000-0000-0000-000000000003"), "[\"1h\",\"4h\",\"1d\"]", "Zaman", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 4, "\"4h\"", null, "Piyasa yön filtresinin zaman aralığı.", 30, 1, "regime_timeframe", "Rejim zaman dilimi", null, null, null, null, 1, true, null, true, 1, null, null, null, null, null },
                    { new Guid("30000000-0000-0000-0000-000000000004"), "[\"LONG\",\"SHORT\"]", "Yön", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 4, "[\"LONG\",\"SHORT\"]", null, "Long ve/veya short yönleri.", 40, 1, "allowed_directions", "İşlem yönü", null, null, null, null, 1, true, null, false, 1, null, null, null, null, null },
                    { new Guid("30000000-0000-0000-0000-000000000005"), null, "Risk", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 2, "0.01", null, "Tek bir stop gerçekleştiğinde hedeflenen azami portföy riski.", 50, 1, "risk_per_trade", "İşlem başına risk", "0.02", "0.005", null, null, 1, true, null, false, 1, null, "0.001", "%", null, null },
                    { new Guid("30000000-0000-0000-0000-000000000006"), null, "Risk", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1, "2", null, "Aynı anda taşınabilecek pozisyon sayısı.", 60, 1, "max_positions", "Azami açık pozisyon", "20", "1", null, null, 1, true, null, false, 1, null, "1", null, null, null },
                    { new Guid("30000000-0000-0000-0000-000000000007"), null, "Risk", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 2, "0.02", null, "Tüm açık stop risklerinin portföye oranı.", 70, 2, "max_total_risk", "Toplam açık risk", "0.10", "0.005", null, null, 2, true, null, false, 1, null, "0.005", "%", null, null },
                    { new Guid("30000000-0000-0000-0000-000000000008"), null, "Risk", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 2, "0.10", null, "Motorun risk durdurmasına gireceği portföy düşüşü.", 80, 2, "max_drawdown", "Maksimum drawdown", "0.20", "0.05", null, null, 2, true, null, false, 1, null, "0.01", "%", null, null },
                    { new Guid("30000000-0000-0000-0000-000000000009"), null, "Çıkış", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 2, "1.5", null, "Başlangıç stop mesafesinin volatilite katsayısı.", 90, 2, "stop_atr_multiplier", "Stop ATR çarpanı", "5", "0.5", null, null, 2, true, null, false, 1, null, "0.1", "ATR", null, null },
                    { new Guid("30000000-0000-0000-0000-000000000010"), null, "Çıkış", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 2, "1.5", null, "İlk kısmi çıkışın risk katsayısı.", 100, 2, "tp1_r_multiple", "İlk kâr alma", "5", "0.5", null, null, 2, true, null, false, 1, null, "0.1", "R", null, null },
                    { new Guid("30000000-0000-0000-0000-000000000011"), null, "Çıkış", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 2, "2.2", null, "Takip eden stop mesafesinin volatilite katsayısı.", 110, 2, "trailing_atr_multiplier", "Trailing ATR çarpanı", "8", "0.5", null, null, 2, true, null, false, 1, null, "0.1", "ATR", null, null },
                    { new Guid("30000000-0000-0000-0000-000000000012"), null, "Risk", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1, "2", null, "Kapanış sonrası aynı coin için beklenecek mum sayısı.", 120, 2, "cooldown_bars", "Bekleme süresi", "48", "0", null, null, 2, true, null, false, 1, null, "1", "mum", null, null },
                    { new Guid("30000000-0000-0000-0000-000000000013"), null, "İndikatör", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 2, "22", null, "Trend gücü filtresinin alt sınırı.", 130, 2, "adx_threshold", "ADX eşiği", "50", "10", null, null, 2, true, null, false, 1, null, "1", null, null, null },
                    { new Guid("30000000-0000-0000-0000-000000000014"), null, "Likidite", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 2, "5000000", null, "Likidite filtresinin günlük hacim tabanı.", 140, 2, "min_quote_volume", "Asgari kotasyon hacmi", "1000000000", "100000", null, null, 2, true, null, false, 1, null, "100000", null, null, null },
                    { new Guid("30000000-0000-0000-0000-000000000015"), null, "Maliyet", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 2, "0.00075", null, "Borsa ve hesap kademesinden otomatik alınan ücret.", 150, 3, "taker_fee_rate", "İşlem ücreti", null, null, null, null, 1, false, null, false, 1, null, null, "%", null, null },
                    { new Guid("30000000-0000-0000-0000-000000000016"), null, "Maliyet", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 2, "2", null, "Backtest alış-satış farkı varsayımı.", 160, 2, "spread_bps", "Spread varsayımı", "100", "0", null, null, 2, true, null, false, 1, null, "0.5", "bps", null, null },
                    { new Guid("30000000-0000-0000-0000-000000000017"), null, "Maliyet", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 2, "5", null, "Backtest ve paper emir kayması varsayımı.", 170, 2, "slippage_bps", "Slippage varsayımı", "100", "0", null, null, 2, true, null, false, 1, null, "0.5", "bps", null, null },
                    { new Guid("30000000-0000-0000-0000-000000000018"), null, "Maliyet", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1, "8", null, "Sözleşme ve veri kaynağından otomatik gelir.", 180, 3, "funding_interval_hours", "Funding aralığı", null, null, null, null, 1, false, null, false, 1, null, null, "saat", null, null }
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000001"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000002"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000003"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000004"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000005"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000006"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000007"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000008"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000009"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000010"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000011"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000012"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000013"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000014"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000015"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000016"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000017"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000018"));
        }
    }
}
