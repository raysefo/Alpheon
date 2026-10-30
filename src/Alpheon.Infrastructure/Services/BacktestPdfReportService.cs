using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;

namespace Alpheon.Infrastructure.Services;

public sealed class BacktestPdfReportService(
    IDbContextFactory<ApplicationDbContext> dbFactory,
    IEntitlementService entitlements,
    IAuditWriter audit,
    IBacktestEvidenceAttestationService attestations) : IBacktestPdfReportService
{
    private static readonly CultureInfo TrCulture = CultureInfo.GetCultureInfo("tr-TR");

    public async Task<BacktestArtifactFile> GenerateAsync(
        Guid workspaceId,
        string userId,
        Guid runId,
        CancellationToken cancellationToken = default)
    {
        if (workspaceId == Guid.Empty || runId == Guid.Empty || string.IsNullOrWhiteSpace(userId))
            throw new UnauthorizedAccessException("PDF raporu için geçerli kullanıcı ve çalışma alanı gerekir.");

        await entitlements.RequireFeatureAsync(workspaceId, PlanFeature.PriorityReports, cancellationToken);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var role = await db.WorkspaceMemberships.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.WorkspaceId == workspaceId && item.UserId == userId && item.IsActive)
            .Select(item => (WorkspaceRole?)item.Role)
            .SingleOrDefaultAsync(cancellationToken);
        if (!WorkspaceRolePermissions.CanRead(role))
            throw new UnauthorizedAccessException("Bu backtest raporunu indirme yetkiniz yok.");

        var source = await db.BacktestRuns.IgnoreQueryFilters().AsNoTracking()
            .Where(item => item.Id == runId && item.WorkspaceId == workspaceId && item.State == BacktestState.Succeeded)
            .Select(item => new BacktestPdfSource(
                item.Id,
                item.StrategyVersionId,
                item.StrategyVersion!.StrategyDefinition!.Name,
                item.StrategyVersion.VersionNumber,
                item.StrategyVersion.CanonicalConfigJson,
                item.ConfigHash,
                item.EngineVersion,
                item.DataSetId,
                item.DataHash,
                item.StartAt,
                item.EndAt,
                item.CompletedAt,
                item.MetricsJson,
                item.GateResultsJson,
                item.TradeLedgerHash,
                item.SignalLedgerHash,
                item.ArtifactRetainUntil,
                item.ArtifactsDeletedAt))
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new FileNotFoundException("Başarılı backtest raporu bulunamadı.");

        var attestation = await attestations.IssueAsync(workspaceId, userId, runId, cancellationToken);
        var model = BuildModel(source, DateTimeOffset.UtcNow) with
        {
            VerificationCode = attestation.VerificationCode,
            VerificationPath = attestation.RelativeVerificationPath,
            VerificationValidUntil = attestation.Evidence.ValidUntil
        };
        var bytes = BacktestPdfRenderer.Render(model);
        await audit.WriteAsync(workspaceId, userId, "backtest.pdf.generated", $"backtest:{runId:N}",
            new { bytes = bytes.Length, gateStatus = model.AllGatesPassed }, cancellationToken);
        return new(new MemoryStream(bytes, writable: false), $"alpheon-{runId:N}-kanit-raporu.pdf", "application/pdf", bytes.Length);
    }

    internal static BacktestPdfModel BuildModel(BacktestPdfSource source, DateTimeOffset generatedAt)
    {
        var config = ParseObject(source.CanonicalConfigJson);
        var metrics = ParseObject(source.MetricsJson);
        var instruments = ReadInstrumentArray(config, "selected_instruments", 20);
        var settlement = ReadAsset(config, "settlement_asset") ?? ReadAsset(config, "quote_asset") ?? "Belirtilmedi";
        var market = ReadMarket(config, "market_type");
        var boundedMetrics = source.MetricsJson is { Length: <= 2_000_000 } ? source.MetricsJson : null;
        var costs = BacktestCostBreakdownParser.TryParse(boundedMetrics, out var parsedCosts) ? parsedCosts : null;

        return new(
            source.Id,
            Clean(source.StrategyName, 100),
            source.VersionNumber,
            source.StartAt,
            source.EndAt,
            source.CompletedAt,
            generatedAt,
            Clean(source.EngineVersion, 60),
            Clean(source.DataSetId, 100),
            settlement,
            market,
            instruments.Count == 0 ? ["Enstrüman bilgisi kayıtta yok"] : instruments,
            BacktestGatePolicy.AllPassed(source.GateResultsJson),
            [
                new("İşlem", Metric(metrics, "trades", "0")),
                new("Net PnL", $"{Metric(metrics, "portfolio_net_pnl", Metric(metrics, "net_pnl", "-"))} {settlement}"),
                new("Kazanma oranı", PercentMetric(metrics, "win_rate")),
                new("Profit factor", Metric(metrics, "profit_factor", "-")),
                new("Beklenen değer", Metric(metrics, "expectancy", "-")),
                new("Maksimum düşüş", PercentMetric(metrics, "max_drawdown"))
            ],
            costs is null ? [] :
            [
                new("Brüt PnL", Money(costs.GrossPnlBeforeCosts, settlement)),
                new("Komisyon", Money(costs.Fees, settlement)),
                new("Funding", Money(costs.Funding, settlement)),
                new("Spread / kayma", Money(costs.ExecutionCosts, settlement)),
                new("Muhasebe", costs.IsReconciled ? "Tutarlı" : "Fark bulundu")
            ],
            [
                new("Ayar hash'i", Hash(source.ConfigHash)),
                new("Veri hash'i", Hash(source.DataHash)),
                new("Trade defteri", Hash(source.TradeLedgerHash)),
                new("Sinyal defteri", Hash(source.SignalLedgerHash))
            ],
            BacktestArtifactRetentionPolicy.IsAvailable(source.ArtifactRetainUntil, source.ArtifactsDeletedAt, generatedAt),
            source.ArtifactRetainUntil);
    }

    private static JsonElement ParseObject(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > 2_000_000) return default;
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : default;
        }
        catch (JsonException) { return default; }
    }

    private static IReadOnlyList<string> ReadInstrumentArray(JsonElement root, string key, int maximum)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.Array)
            return [];
        return value.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String)
            .Select(x => Clean(x.GetString(), 40).ToUpperInvariant())
            .Where(x => Regex.IsMatch(x, "^[A-Z0-9]{2,16}/[A-Z0-9]{2,16}$", RegexOptions.CultureInvariant))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(maximum).ToArray();
    }

    private static string? ReadAsset(JsonElement root, string key)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.String)
            return null;
        var candidate = Clean(value.GetString(), 16).ToUpperInvariant();
        return Regex.IsMatch(candidate, "^[A-Z0-9]{2,16}$", RegexOptions.CultureInvariant) ? candidate : null;
    }

    private static string ReadMarket(JsonElement root, string key)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.String)
            return "Belirtilmedi";
        var candidate = Clean(value.GetString(), 24).ToUpperInvariant();
        return candidate is "SPOT" or "PERPETUAL" ? candidate : "Belirtilmedi";
    }

    private static string Metric(JsonElement root, string key, string fallback)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.Number || !value.TryGetDecimal(out var number))
            return fallback;
        return number.ToString("0.####", TrCulture);
    }

    private static string PercentMetric(JsonElement root, string key)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.Number || !value.TryGetDecimal(out var number))
            return "-";
        return $"%{(number * 100).ToString("0.##", TrCulture)}";
    }

    private static string Money(decimal value, string settlement) => $"{value.ToString("0.########", TrCulture)} {settlement}";
    private static string Hash(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit) ? value.ToLowerInvariant() : "Eksik / geçersiz";
    private static string Clean(string? value, int maximum) => Regex.Replace(value ?? string.Empty, @"[\p{C}\r\n\t]+", " ").Trim() is var clean && clean.Length > maximum ? clean[..maximum] : clean;
}

internal sealed record BacktestPdfSource(
    Guid Id, Guid StrategyVersionId, string StrategyName, int VersionNumber, string CanonicalConfigJson,
    string ConfigHash, string EngineVersion, string DataSetId, string DataHash, DateTimeOffset StartAt,
    DateTimeOffset EndAt, DateTimeOffset? CompletedAt, string? MetricsJson, string? GateResultsJson,
    string? TradeLedgerHash, string? SignalLedgerHash, DateTimeOffset? ArtifactRetainUntil, DateTimeOffset? ArtifactsDeletedAt);

internal sealed record BacktestPdfLine(string Label, string Value);

internal sealed record BacktestPdfModel(
    Guid RunId, string StrategyName, int VersionNumber, DateTimeOffset StartAt, DateTimeOffset EndAt,
    DateTimeOffset? CompletedAt, DateTimeOffset GeneratedAt, string EngineVersion, string DataSetId,
    string SettlementAsset, string MarketType, IReadOnlyList<string> Instruments, bool AllGatesPassed,
    IReadOnlyList<BacktestPdfLine> Metrics, IReadOnlyList<BacktestPdfLine> Costs,
    IReadOnlyList<BacktestPdfLine> Hashes, bool RawArtifactsAvailable, DateTimeOffset? ArtifactRetainUntil,
    string? VerificationCode = null, string? VerificationPath = null, DateTimeOffset? VerificationValidUntil = null);

internal static class BacktestPdfRenderer
{
    private const string FontFamily = "Alpheon Sans";
    private static readonly object FontLock = new();
    private static bool fontsReady;

    public static byte[] Render(BacktestPdfModel model)
    {
        EnsureFonts();
        using var document = new PdfDocument();
        document.Info.Title = $"Alpheon kanıt raporu - {model.StrategyName}";
        document.Info.Subject = "Backtest karar ve bütünlük kanıtı";
        document.Info.Author = "Alpheon";
        using var canvas = new PdfCanvas(document);

        canvas.Hero("ALPHEON", "Backtest kanıt raporu", $"Rapor kimliği  {model.RunId:D}");
        canvas.Status(model.AllGatesPassed ? "KARAR KAPILARI GEÇTİ" : "KARAR KAPILARI GEÇMEDİ",
            model.AllGatesPassed ? "Başarı geçmiş veriye aittir; gelecek getiri garantisi değildir." : "Eksik veya başarısız kapılar nedeniyle bu sonuç karar için hazır değildir.",
            model.AllGatesPassed);

        canvas.Section("Strateji ve çalışma bağlamı");
        canvas.Rows([
            new("Strateji", $"{model.StrategyName} · v{model.VersionNumber}"),
            new("Tarih aralığı", $"{model.StartAt:dd.MM.yyyy HH:mm} - {model.EndAt:dd.MM.yyyy HH:mm} UTC"),
            new("Tamamlanma", model.CompletedAt?.ToString("dd.MM.yyyy HH:mm 'UTC'") ?? "Kayıt yok"),
            new("Piyasa", model.MarketType),
            new("Settlement", model.SettlementAsset),
            new("Enstrümanlar", string.Join(", ", model.Instruments)),
            new("Motor / veri seti", $"{model.EngineVersion} · {model.DataSetId}")
        ]);

        canvas.Section("Performans özeti");
        canvas.Rows(model.Metrics, columns: 2);
        if (model.Costs.Count > 0)
        {
            canvas.Section("Maliyet muhasebesi");
            canvas.Rows(model.Costs, columns: 2);
        }

        canvas.Section("Bütünlük kanıtları");
        canvas.Paragraph("Aşağıdaki SHA-256 değerleri kayıtlı strateji ayarını, veri kesitini ve değişmez işlem/sinyal defterlerini tanımlar.");
        canvas.Rows(model.Hashes, monospace: true);

        if (!string.IsNullOrWhiteSpace(model.VerificationCode) && !string.IsNullOrWhiteSpace(model.VerificationPath))
        {
            canvas.Section("Bağımsız doğrulama");
            canvas.Paragraph("Bu kod, rapordaki değişmez backtest özeti ve SHA-256 kanıtlarını Alpheon sunucusundaki yayımlanmış kayıtla eşleştirir.");
            canvas.Rows([
                new("Doğrulama yolu", model.VerificationPath),
                new("Doğrulama kodu", model.VerificationCode),
                new("Geçerlilik", model.VerificationValidUntil?.ToString("dd.MM.yyyy HH:mm 'UTC'") ?? "Belirtilmedi")
            ], monospace: true);
            canvas.Paragraph("Bu sunucu doğrulaması, nitelikli elektronik imza veya PAdES sertifika imzası değildir.");
        }

        canvas.Section("Dosya erişimi ve yorum sınırı");
        canvas.Paragraph(model.RawArtifactsAvailable
            ? $"Ham CSV/JSON kanıt dosyaları kullanılabilir{(model.ArtifactRetainUntil is null ? "." : $"; {model.ArtifactRetainUntil:dd.MM.yyyy HH:mm} UTC tarihine kadar saklanır.")}" 
            : "Ham CSV/JSON kanıt dosyalarının saklama süresi dolmuş veya dosyalar kaldırılmıştır. Bu PDF, veritabanında korunan özet ve hash kanıtlarından yeniden üretilmiştir.");
        canvas.Paragraph("Bu rapor yatırım tavsiyesi değildir. Backtest; kayma, likidite, gecikme, ücret, funding ve piyasa rejimi varsayımlarına bağlı tarihsel bir simülasyondur. Paper ve testnet doğrulaması tamamlanmadan canlı işlem kararı verilmemelidir.");
        canvas.Paragraph($"Üretim zamanı: {model.GeneratedAt:dd.MM.yyyy HH:mm:ss} UTC");

        canvas.AddFooters(model.RunId);
        using var output = new MemoryStream();
        document.Save(output, closeStream: false);
        return output.ToArray();
    }

    private static void EnsureFonts()
    {
        if (fontsReady) return;
        lock (FontLock)
        {
            if (fontsReady) return;
            if (GlobalFontSettings.FontResolver is null)
                GlobalFontSettings.FontResolver = new AlpheonFontResolver();
            fontsReady = true;
        }
    }

    private sealed class PdfCanvas : IDisposable
    {
        private readonly PdfDocument document;
        private readonly XFont title = new(FontFamily, 26, XFontStyleEx.Bold);
        private readonly XFont heading = new(FontFamily, 14, XFontStyleEx.Bold);
        private readonly XFont body = new(FontFamily, 9.5, XFontStyleEx.Regular);
        private readonly XFont bodyBold = new(FontFamily, 9.5, XFontStyleEx.Bold);
        private readonly XFont mono = new(FontFamily, 7.2, XFontStyleEx.Regular);
        private XGraphics graphics = null!;
        private PdfPage page = null!;
        private double y;
        private const double Margin = 42;
        private const double Bottom = 55;

        public PdfCanvas(PdfDocument document) { this.document = document; NewPage(); }

        public void Hero(string brand, string report, string id)
        {
            graphics.DrawRectangle(new XSolidBrush(XColor.FromArgb(18, 28, 45)), 0, 0, page.Width.Point, 132);
            graphics.DrawString(brand, bodyBold, new XSolidBrush(XColor.FromArgb(83, 221, 193)), new XPoint(Margin, 38));
            graphics.DrawString(report, title, XBrushes.White, new XPoint(Margin, 74));
            graphics.DrawString(id, body, new XSolidBrush(XColor.FromArgb(190, 201, 214)), new XPoint(Margin, 104));
            y = 158;
        }

        public void Status(string label, string detail, bool passed)
        {
            Ensure(62);
            var color = passed ? XColor.FromArgb(20, 133, 105) : XColor.FromArgb(177, 72, 55);
            graphics.DrawRoundedRectangle(new XPen(color, 1), new XSolidBrush(XColor.FromArgb(246, 250, 249)), Margin, y, page.Width.Point - Margin * 2, 48, 5, 5);
            graphics.DrawString(label, bodyBold, new XSolidBrush(color), new XPoint(Margin + 14, y + 18));
            DrawWrapped(detail, body, new XSolidBrush(XColor.FromArgb(68, 78, 92)), Margin + 14, y + 25, page.Width.Point - Margin * 2 - 28, 12);
            y += 64;
        }

        public void Section(string text)
        {
            Ensure(42);
            y += 8;
            graphics.DrawString(text, heading, new XSolidBrush(XColor.FromArgb(24, 35, 51)), new XPoint(Margin, y + 14));
            graphics.DrawLine(new XPen(XColor.FromArgb(83, 221, 193), 2), Margin, y + 22, Margin + 42, y + 22);
            y += 34;
        }

        public void Paragraph(string text)
        {
            var lines = Wrap(text, body, page.Width.Point - Margin * 2);
            Ensure(lines.Count * 13 + 8);
            foreach (var line in lines)
            {
                graphics.DrawString(line, body, new XSolidBrush(XColor.FromArgb(60, 70, 83)), new XPoint(Margin, y + 10));
                y += 13;
            }
            y += 6;
        }

        public void Rows(IReadOnlyList<BacktestPdfLine> rows, int columns = 1, bool monospace = false)
        {
            var width = (page.Width.Point - Margin * 2 - (columns - 1) * 10) / columns;
            for (var i = 0; i < rows.Count; i += columns)
            {
                var block = rows.Skip(i).Take(columns).ToArray();
                var heights = block.Select(row => 22 + Wrap(row.Value, monospace ? mono : bodyBold, width - 20).Count * 11).ToArray();
                var height = Math.Max(columns > 1 ? 36 : 42, heights.Max());
                var gap = columns > 1 ? 5 : 7;
                Ensure(height + gap);
                for (var col = 0; col < block.Length; col++)
                {
                    var x = Margin + col * (width + 10);
                    graphics.DrawRoundedRectangle(new XPen(XColor.FromArgb(220, 226, 232), .7), new XSolidBrush(XColor.FromArgb(249, 250, 252)), x, y, width, height, 4, 4);
                    graphics.DrawString(block[col].Label, body, new XSolidBrush(XColor.FromArgb(105, 113, 124)), new XPoint(x + 10, y + 15));
                    DrawWrapped(block[col].Value, monospace ? mono : bodyBold, new XSolidBrush(XColor.FromArgb(28, 37, 50)), x + 10, y + 22, width - 20, 11);
                }
                y += height + gap;
            }
        }

        public void AddFooters(Guid runId)
        {
            graphics.Dispose();
            for (var i = 0; i < document.PageCount; i++)
            {
                using var footer = XGraphics.FromPdfPage(document.Pages[i]);
                footer.DrawLine(new XPen(XColor.FromArgb(224, 229, 234), .7), Margin, document.Pages[i].Height.Point - 36, document.Pages[i].Width.Point - Margin, document.Pages[i].Height.Point - 36);
                footer.DrawString($"Alpheon · {runId.ToString("N")[..10]}", mono, new XSolidBrush(XColor.FromArgb(110, 118, 128)), new XPoint(Margin, document.Pages[i].Height.Point - 20));
                var pageLabel = $"{i + 1} / {document.PageCount}";
                var pageLabelWidth = footer.MeasureString(pageLabel, mono).Width;
                footer.DrawString(pageLabel, mono, new XSolidBrush(XColor.FromArgb(110, 118, 128)),
                    new XPoint(document.Pages[i].Width.Point - Margin - pageLabelWidth, document.Pages[i].Height.Point - 20));
            }
            graphics = null!;
        }

        private void Ensure(double height) { if (y + height > page.Height.Point - Bottom) NewPage(); }

        private void NewPage()
        {
            graphics?.Dispose();
            page = document.AddPage();
            page.Size = PdfSharp.PageSize.A4;
            graphics = XGraphics.FromPdfPage(page);
            graphics.DrawRectangle(new XSolidBrush(XColor.FromArgb(255, 255, 255)), 0, 0, page.Width.Point, page.Height.Point);
            y = Margin;
        }

        private void DrawWrapped(string text, XFont font, XBrush brush, double x, double top, double width, double lineHeight)
        {
            foreach (var line in Wrap(text, font, width))
            {
                graphics.DrawString(line, font, brush, new XPoint(x, top + lineHeight));
                top += lineHeight;
            }
        }

        private IReadOnlyList<string> Wrap(string text, XFont font, double width)
        {
            var result = new List<string>();
            var current = string.Empty;
            foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var candidate = current.Length == 0 ? word : $"{current} {word}";
                if (graphics.MeasureString(candidate, font).Width <= width) current = candidate;
                else
                {
                    if (current.Length > 0) result.Add(current);
                    current = word;
                }
            }
            if (current.Length > 0) result.Add(current);
            return result.Count == 0 ? [string.Empty] : result;
        }

        public void Dispose() => graphics?.Dispose();
    }

    private sealed class AlpheonFontResolver : IFontResolver
    {
        private readonly byte[] regular;
        private readonly byte[] bold;

        public AlpheonFontResolver()
        {
            regular = File.ReadAllBytes(FindFont(false));
            bold = File.ReadAllBytes(FindFont(true));
        }

        public FontResolverInfo ResolveTypeface(string familyName, bool isBold, bool isItalic) =>
            new(isBold ? "AlpheonSans-Bold" : "AlpheonSans-Regular", isItalic, false);

        public byte[]? GetFont(string faceName) => faceName == "AlpheonSans-Bold" ? bold : regular;

        private static string FindFont(bool bold)
        {
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            var candidates = bold
                ? new[] { Path.Combine(windows, "arialbd.ttf"), "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf", "/usr/share/fonts/truetype/liberation2/LiberationSans-Bold.ttf", "/System/Library/Fonts/Supplemental/Arial Bold.ttf" }
                : new[] { Path.Combine(windows, "arial.ttf"), "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf", "/usr/share/fonts/truetype/liberation2/LiberationSans-Regular.ttf", "/System/Library/Fonts/Supplemental/Arial.ttf" };
            return candidates.FirstOrDefault(File.Exists)
                ?? throw new InvalidOperationException("PDF üretimi için Arial, DejaVu Sans veya Liberation Sans fontu sunucuda bulunamadı.");
        }
    }
}
