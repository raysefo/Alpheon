using System.Net.Http.Json;
using System.Text.Json;
using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Engine;
using Alpheon.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Alpheon.Infrastructure.Services;

public sealed class WorkspaceRiskService(IDbContextFactory<ApplicationDbContext> factory,
    IOptions<PythonEngineOptions> options, HttpClient client) : IWorkspaceRiskService
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    public async Task<WorkspaceRiskSnapshot> ReadAsync(Guid workspaceId, string userId, int lookbackDays = 30,
        CancellationToken cancellationToken = default)
    {
        if (lookbackDays is not (30 or 90)) throw new InvalidOperationException("Risk geçmişi 30 veya 90 gün olabilir.");
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var role = await db.WorkspaceMemberships.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.WorkspaceId == workspaceId && x.UserId == userId && x.IsActive)
            .Select(x => (WorkspaceRole?)x.Role).SingleOrDefaultAsync(cancellationToken);
        if (!WorkspaceRolePermissions.CanRead(role)) throw new UnauthorizedAccessException("Çalışma alanını okuma yetkiniz yok.");
        var deployments = await db.Deployments.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.WorkspaceId == workspaceId && x.StartedAt != null).ToListAsync(cancellationToken);
        var allRoutes = await db.EngineInstances.IgnoreQueryFilters().AsNoTracking().ToListAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var result = new List<RiskEngine>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in deployments.Where(x => x.Mode == DeploymentMode.Paper).GroupBy(x => x.EngineInstanceId))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var engine = allRoutes.SingleOrDefault(x => x.WorkspaceId == workspaceId && x.Id == group.Key);
            var asset = group.Select(x => x.SettlementAsset).Distinct().Count() == 1 ? group.First().SettlementAsset : "Bilinmiyor";
            var name = string.Join(" / ", group.Select(x => x.Name));
            var id = engine?.Id ?? group.First().Id;
            RiskEngine Missing(string message) => new(id, name, asset, "unavailable", message, null, null, null, 0, [], []);
            if (engine is null || !Uri.TryCreate(engine.BaseUrl.TrimEnd('/') + '/', UriKind.Absolute, out var uri) ||
                uri.Scheme is not ("http" or "https") || !uri.IsLoopback || string.IsNullOrWhiteSpace(engine.DatabasePath) ||
                allRoutes.Any(x => x.WorkspaceId != workspaceId && (SameRoute(x.BaseUrl, engine.BaseUrl) || SameLedger(x.DatabasePath, engine.DatabasePath))) ||
                allRoutes.Any(x => x.Id != engine.Id && SameRoute(x.BaseUrl, engine.BaseUrl)))
            { result.Add(Missing("Motor adresi/kayıt defteri izolasyonu doğrulanamadı.")); continue; }
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(uri, $"internal/v1/risk-evidence?days={lookbackDays}"));
                request.Headers.Add("X-Alpheon-Workspace-Id", workspaceId.ToString("D"));
                request.Headers.Add("X-Alpheon-Internal-Key", WorkspaceEngineApiKey.Derive(options.Value.ApiKey, workspaceId, engine.Id));
                using var response = await client.SendAsync(request, cancellationToken);
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength is > 8_000_000) throw new InvalidDataException("Risk kanıtı çok büyük.");
                var evidence = await response.Content.ReadFromJsonAsync<Evidence>(Json, cancellationToken) ?? throw new InvalidDataException();
                if (evidence.Positions is null || evidence.Markets is null || evidence.Markets.Count > 500 ||
                    evidence.SettlementAsset != asset || evidence.LedgerId is not { Length: 64 } ||
                    !evidence.LedgerId.All(char.IsAsciiHexDigit) || evidence.Equity <= 0 ||
                    evidence.TimeframeSeconds is not (900 or 3600 or 14400 or 86400) || evidence.ObservedAt > now.AddMinutes(1) ||
                    evidence.Positions.Count > 500 || evidence.Positions.Select(x => x.PositionId).Distinct().Count() != evidence.Positions.Count ||
                    evidence.Positions.Any(x => string.IsNullOrWhiteSpace(x.PositionId) || !x.Symbol.EndsWith(asset, StringComparison.Ordinal) ||
                        x.Direction is not ("LONG" or "SHORT") || x.RemainingQty <= 0 || x.EntryPrice <= 0 || x.CurrentStop <= 0) ||
                    evidence.Markets.Select(m => m.Symbol).Distinct().Count() != evidence.Markets.Count ||
                    evidence.Markets.Any(m => m.Prices is null || m.Prices.Count > lookbackDays * 86400 / evidence.TimeframeSeconds + 3 ||
                        m.Prices.Where((p, i) => p.Close <= 0 || p.At > evidence.ObservedAt || (i > 0 && p.At <= m.Prices[i - 1].At)).Any()))
                    throw new InvalidDataException("Risk kanıtı doğrulanamadı.");
                var stale = evidence.ObservedAt < now.AddMinutes(-5) || evidence.Positions.Any(x => x.MarkPrice is null or <= 0 ||
                    x.PriceAt is null || x.PriceAt > evidence.ObservedAt || now - x.PriceAt > TimeSpan.FromSeconds(evidence.TimeframeSeconds * 2));
                var status = stale ? "stale" : "fresh";
                var message = stale ? "Gözlem veya son kapanmış mum fiyatı eski/eksik; toplam hesap kapsamı dışında." : null;
                if (!stale && !seen.Add(evidence.LedgerId)) { status = "duplicate"; message = "Bu kayıt defteri daha önce sayıldı; yeniden eklenmedi."; }
                result.Add(new(id, name, asset, status, message, evidence.LedgerId, evidence.ObservedAt,
                    evidence.Equity, evidence.TimeframeSeconds, evidence.Positions, evidence.Markets));
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            { result.Add(Missing("Motor okuma süresi doldu; risk bilinmiyor.")); }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidDataException or OverflowException)
            { result.Add(Missing("Motor kanıtı alınamadı veya doğrulanamadı; risk bilinmiyor.")); }
        }
        return new(now, lookbackDays, result, deployments.Count(x => x.Mode == DeploymentMode.Testnet));
    }
    private static bool SameRoute(string a, string b) => string.Equals(a.TrimEnd('/'), b.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
    private static bool SameLedger(string a, string b)
    {
        try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch (ArgumentException) { return true; }
    }
    private sealed record Evidence(string LedgerId, string SettlementAsset, DateTimeOffset ObservedAt, decimal Equity,
        int TimeframeSeconds, List<RiskPosition> Positions, List<RiskMarket> Markets);
}
