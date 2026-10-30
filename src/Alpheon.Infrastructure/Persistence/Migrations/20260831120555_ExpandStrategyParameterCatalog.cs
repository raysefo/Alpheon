using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Alpheon.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ExpandStrategyParameterCatalog : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.UpdateData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000008"),
                columns: new[] { "AllowedValuesJson", "ExposureTier", "MaximumValueJson", "RequiredPlanFeature", "StepValueJson" },
                values: new object[] { "[0.05,0.075,0.10]", 1, "0.10", 1, "0.025" });

            migrationBuilder.UpdateData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000009"),
                columns: new[] { "AllowedValuesJson", "ExposureTier", "MaximumValueJson", "MinimumValueJson", "RequiredPlanFeature" },
                values: new object[] { "[1.2,1.5,2.0]", 1, "3", "1", 1 });

            migrationBuilder.UpdateData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000010"),
                columns: new[] { "AllowedValuesJson", "ExposureTier", "MaximumValueJson", "MinimumValueJson", "RequiredPlanFeature" },
                values: new object[] { "[1,1.5,2,3]", 1, "3", "1", 1 });

            migrationBuilder.UpdateData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000011"),
                columns: new[] { "AllowedValuesJson", "DefaultValueJson", "ExposureTier", "MaximumValueJson", "MinimumValueJson", "RequiredPlanFeature" },
                values: new object[] { "[1.5,2,2.4,3]", "2.4", 1, "4", "1", 1 });

            migrationBuilder.UpdateData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000012"),
                column: "MaximumValueJson",
                value: "8");

            migrationBuilder.UpdateData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000013"),
                columns: new[] { "MaximumValueJson", "MinimumValueJson" },
                values: new object[] { "35", "12" });

            migrationBuilder.UpdateData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000016"),
                columns: new[] { "Description", "ExposureTier", "MaximumValueJson", "MinimumValueJson", "RequiredPlanFeature", "RequiresBacktest", "StepValueJson" },
                values: new object[] { "Borsa/order-book kaynağından alınan alış-satış farkı.", 3, null, null, 1, false, null });

            migrationBuilder.InsertData(
                table: "ParameterDefinitions",
                columns: new[] { "Id", "AllowedValuesJson", "Category", "ConflictsWithJson", "CreatedAt", "DataType", "DefaultValueJson", "DeprecatedAt", "Description", "DisplayOrder", "ExposureTier", "Key", "Label", "MaximumValueJson", "MinimumValueJson", "Precision", "ReplacementKey", "RequiredPlanFeature", "RequiresBacktest", "RequiresJson", "RequiresPaperRestart", "SchemaVersion", "ServerValidatorKey", "StepValueJson", "Unit", "UpdatedAt", "VisibleWhenJson" },
                values: new object[,]
                {
                    { new Guid("30000000-0000-0000-0000-000000000019"), null, "Portföy", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 2, "1000", null, "Seçilen settlement varlığı cinsinden sanal başlangıç bakiyesi.", 190, 1, "initial_capital", "Paper başlangıç bakiyesi", "100000000", "100", null, null, 1, true, null, false, 1, null, "100", null, null, null },
                    { new Guid("30000000-0000-0000-0000-000000000020"), "[24,48,72,120]", "Çıkış", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 5, "72", null, "Bir pozisyonun açık kalabileceği azami süre.", 200, 1, "max_hold_hours", "Maksimum tutma", "120", "24", null, null, 1, true, null, false, 1, null, "24", "saat", null, null },
                    { new Guid("30000000-0000-0000-0000-000000000021"), "[0.15,0.30,0.45]", "Risk", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 2, "0.45", null, "Coin başına hedeflenen portföy tahsisi.", 210, 1, "target_position_allocation", "Hedef tahsis", "0.45", "0.15", null, null, 1, true, null, false, 1, null, "0.15", "%", null, null },
                    { new Guid("30000000-0000-0000-0000-000000000022"), "[0.20,0.35,0.50]", "Risk", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 2, "0.50", null, "Tek coinin erişebileceği azami nominal oran.", 220, 1, "max_symbol_notional", "Sembol tavanı", "1", "0.20", null, null, 1, true, null, false, 1, null, "0.05", "%", null, null },
                    { new Guid("30000000-0000-0000-0000-000000000023"), null, "Risk", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 2, "0.90", null, "Tüm açık pozisyonların toplam nominal tavanı.", 230, 2, "max_gross_notional", "Brüt pozisyon tavanı", "1", "0.25", null, null, 2, true, null, false, 1, null, "0.05", "%", null, null },
                    { new Guid("30000000-0000-0000-0000-000000000024"), "[0.01,0.015,0.025]", "Risk", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 2, "0.025", null, "Günlük net kayıp bu orana ulaştığında yeni girişleri durdurur.", 240, 1, "daily_loss_limit", "Günlük kayıp sınırı", "0.025", "0.01", null, null, 1, true, null, false, 1, null, "0.005", "%", null, null },
                    { new Guid("30000000-0000-0000-0000-000000000025"), "[3,4,5]", "Risk", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1, "4", null, "Ardışık net kayıp sonrasında yeni girişleri durdurur.", 250, 1, "max_consecutive_losses", "Ardışık kayıp sınırı", "5", "3", null, null, 1, true, null, false, 1, null, "1", null, null, null },
                    { new Guid("30000000-0000-0000-0000-000000000026"), "[0.25,0.40,0.50,0.75]", "Çıkış", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 2, "0.40", null, "TP1'de kapatılacak pozisyon oranı.", 260, 1, "tp1_fraction", "İlk hedef kapanış oranı", "0.75", "0.25", null, null, 1, true, null, false, 1, null, "0.05", "%", null, null },
                    { new Guid("30000000-0000-0000-0000-000000000027"), null, "Risk", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 2, "0.01", null, "Korelasyon grubunun toplam stop riski.", 270, 2, "max_cluster_risk", "Cluster riski", "0.02", "0.005", null, null, 2, true, null, false, 1, null, "0.001", "%", null, null },
                    { new Guid("30000000-0000-0000-0000-000000000028"), "[1,2]", "Risk", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1, "1", null, "Aynı korelasyon grubundaki açık pozisyon sayısı.", 280, 2, "max_cluster_positions", "Cluster pozisyonu", "2", "1", null, null, 2, true, null, false, 1, null, "1", null, null, null },
                    { new Guid("30000000-0000-0000-0000-000000000029"), null, "İndikatör", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1, "20", null, "Volatilite ölçüm penceresi.", 290, 2, "atr_period", "ATR periyodu", "50", "10", null, null, 2, true, null, false, 1, null, "1", null, null, null },
                    { new Guid("30000000-0000-0000-0000-000000000030"), null, "İndikatör", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1, "14", null, "Trend gücü ölçüm penceresi.", 300, 2, "adx_period", "ADX periyodu", "30", "7", null, null, 2, true, null, false, 1, null, "1", null, null, null },
                    { new Guid("30000000-0000-0000-0000-000000000031"), null, "İndikatör", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 2, "0.18", null, "Temel trend verimliliği alt sınırı.", 310, 2, "efficiency_threshold", "Efficiency eşiği", "0.60", "0.10", null, null, 2, true, null, false, 1, null, "0.01", null, null, null },
                    { new Guid("30000000-0000-0000-0000-000000000032"), null, "İndikatör", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 2, "22", null, "Devam girişlerinde temel ADX'ten düşük olamayan eşik.", 320, 2, "continuation_adx_threshold", "Continuation ADX", "45", "12", null, null, 2, true, null, false, 1, null, "1", null, null, null },
                    { new Guid("30000000-0000-0000-0000-000000000033"), null, "İndikatör", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 2, "0.40", null, "Devam girişlerinin verimlilik eşiği.", 330, 2, "continuation_efficiency_threshold", "Continuation efficiency", "0.80", "0.10", null, null, 2, true, null, false, 1, null, "0.01", null, null, null },
                    { new Guid("30000000-0000-0000-0000-000000000034"), null, "İndikatör", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 2, "0.25", null, "Devam girişlerinin ATR momentum eşiği.", 340, 2, "continuation_momentum_atr", "Continuation momentum", "1", "0.10", null, null, 2, true, null, false, 1, null, "0.05", "ATR", null, null },
                    { new Guid("30000000-0000-0000-0000-000000000035"), null, "İndikatör", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1, "20", null, "Kırılım ölçüm penceresi.", 350, 2, "breakout_lookback", "Breakout lookback", "100", "5", null, null, 2, true, null, false, 1, null, "1", "mum", null, null },
                    { new Guid("30000000-0000-0000-0000-000000000036"), null, "İndikatör", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 2, "1.05", null, "Ortalama hacme göre minimum tetik oranı.", 360, 2, "trigger_volume_ratio", "Hacim tetik oranı", "3", "0.8", null, null, 2, true, null, false, 1, null, "0.05", null, null, null },
                    { new Guid("30000000-0000-0000-0000-000000000037"), null, "İndikatör", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 2, "2.75", null, "Kırılım girişinin trendden uzaklaşma tavanı.", 370, 2, "max_extension_atr", "Maksimum uzama", "5", "1", null, null, 2, true, null, false, 1, null, "0.1", "ATR", null, null },
                    { new Guid("30000000-0000-0000-0000-000000000038"), null, "İndikatör", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 2, "0.50", null, "Rejim volatilitesi alt oranı.", 380, 2, "regime_atr_floor_ratio", "Rejim ATR tabanı", "1.5", "0.25", null, null, 2, true, null, false, 1, null, "0.05", null, null, null },
                    { new Guid("30000000-0000-0000-0000-000000000039"), null, "Likidite", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 2, "0.60", null, "Benchmark duyarlılığı alt sınırı.", 390, 2, "beta_min", "Minimum beta", "1.5", "0", null, null, 2, true, null, false, 1, null, "0.05", null, null, null },
                    { new Guid("30000000-0000-0000-0000-000000000040"), null, "Likidite", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 2, "2.20", null, "Benchmark duyarlılığı üst sınırı.", 400, 2, "beta_max", "Maksimum beta", "3", "1", null, null, 2, true, null, false, 1, null, "0.05", null, null, null },
                    { new Guid("30000000-0000-0000-0000-000000000041"), null, "Likidite", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 2, "4.8", null, "Aşırı volatil coinleri eleme tavanı.", 410, 2, "max_atr_pct", "Maksimum ATR", "8", "2", null, null, 2, true, null, false, 1, null, "0.1", "%", null, null },
                    { new Guid("30000000-0000-0000-0000-000000000042"), null, "Maliyet", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 2, "1", null, "Maliyet sonrası minimum risk/getiri oranı.", 420, 2, "min_net_r_multiple", "Minimum net R", "2", "0.75", null, null, 2, true, null, false, 1, null, "0.05", "R", null, null },
                    { new Guid("30000000-0000-0000-0000-000000000043"), null, "Evren", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1, "20", null, "Plan sınırını aşmadan kullanılacak coin sayısı.", 430, 1, "universe_size", "Coin evreni büyüklüğü", "50", "1", null, null, 1, true, null, false, 1, null, "1", null, null, null },
                    { new Guid("30000000-0000-0000-0000-000000000044"), null, "Evren", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1, "30", null, "Likidite sıralamasının geriye bakış günü.", 440, 2, "universe_lookback_days", "Evren hacim penceresi", "90", "14", null, null, 2, true, null, false, 1, null, "1", "gün", null, null },
                    { new Guid("30000000-0000-0000-0000-000000000045"), "[\"spot\",\"perpetual\"]", "Piyasa", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 4, "\"spot\"", null, "Spot veya perpetual işlem pazarı.", 450, 1, "market_type", "Piyasa türü", null, null, null, null, 1, true, null, false, 1, null, null, null, null, null },
                    { new Guid("30000000-0000-0000-0000-000000000046"), null, "Piyasa", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 3, "\"TRY\"", null, "Borsada fiyatın ifade edildiği varlık; USDT zorunlu değildir.", 460, 1, "quote_asset", "Kotasyon varlığı", null, null, null, null, 1, true, null, false, 1, null, null, null, null, null },
                    { new Guid("30000000-0000-0000-0000-000000000047"), null, "Piyasa", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 3, "\"TRY\"", null, "PnL ve maliyetlerin muhasebeleştirildiği borsa varlığı.", 470, 3, "settlement_asset", "Settlement varlığı", null, null, null, null, 1, false, null, false, 1, null, null, null, null, null },
                    { new Guid("30000000-0000-0000-0000-000000000048"), null, "Piyasa", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 3, "\"BTCTRY\"", null, "Piyasa ve quote varlığına uygun rejim referansı.", 480, 3, "benchmark_symbol", "Benchmark", null, null, null, null, 1, false, null, false, 1, null, null, null, null, null },
                    { new Guid("30000000-0000-0000-0000-000000000049"), null, "Evren", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 0, "true", null, "Seçili çiftler içinde likidite/veri filtresi uygular.", 490, 1, "dynamic_universe", "Dinamik evren", null, null, null, null, 1, true, null, false, 1, null, null, null, null, null },
                    { new Guid("30000000-0000-0000-0000-000000000050"), null, "Maliyet", null, new DateTimeOffset(new DateTime(2026, 8, 31, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 2, "0", null, "Boşluklu çıkışlarda veri kaynağından hesaplanan ek kayma.", 500, 3, "gap_slippage_pct", "Gap kayması", null, null, null, null, 1, false, null, false, 1, null, null, "%", null, null }
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000019"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000020"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000021"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000022"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000023"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000024"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000025"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000026"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000027"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000028"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000029"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000030"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000031"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000032"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000033"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000034"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000035"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000036"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000037"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000038"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000039"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000040"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000041"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000042"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000043"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000044"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000045"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000046"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000047"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000048"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000049"));

            migrationBuilder.DeleteData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000050"));

            migrationBuilder.UpdateData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000008"),
                columns: new[] { "AllowedValuesJson", "ExposureTier", "MaximumValueJson", "RequiredPlanFeature", "StepValueJson" },
                values: new object[] { null, 2, "0.20", 2, "0.01" });

            migrationBuilder.UpdateData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000009"),
                columns: new[] { "AllowedValuesJson", "ExposureTier", "MaximumValueJson", "MinimumValueJson", "RequiredPlanFeature" },
                values: new object[] { null, 2, "5", "0.5", 2 });

            migrationBuilder.UpdateData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000010"),
                columns: new[] { "AllowedValuesJson", "ExposureTier", "MaximumValueJson", "MinimumValueJson", "RequiredPlanFeature" },
                values: new object[] { null, 2, "5", "0.5", 2 });

            migrationBuilder.UpdateData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000011"),
                columns: new[] { "AllowedValuesJson", "DefaultValueJson", "ExposureTier", "MaximumValueJson", "MinimumValueJson", "RequiredPlanFeature" },
                values: new object[] { null, "2.2", 2, "8", "0.5", 2 });

            migrationBuilder.UpdateData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000012"),
                column: "MaximumValueJson",
                value: "48");

            migrationBuilder.UpdateData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000013"),
                columns: new[] { "MaximumValueJson", "MinimumValueJson" },
                values: new object[] { "50", "10" });

            migrationBuilder.UpdateData(
                table: "ParameterDefinitions",
                keyColumn: "Id",
                keyValue: new Guid("30000000-0000-0000-0000-000000000016"),
                columns: new[] { "Description", "ExposureTier", "MaximumValueJson", "MinimumValueJson", "RequiredPlanFeature", "RequiresBacktest", "StepValueJson" },
                values: new object[] { "Backtest alış-satış farkı varsayımı.", 2, "100", "0", 2, true, "0.5" });
        }
    }
}
