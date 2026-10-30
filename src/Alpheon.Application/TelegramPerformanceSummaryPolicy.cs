using System.Globalization;
using Alpheon.Contracts;

namespace Alpheon.Application;

public sealed record TelegramPerformanceSummaryPeriod(
    string NotificationKind,
    string EventKey,
    DateTimeOffset StartUtc,
    DateTimeOffset EndUtc,
    DateOnly StartLocal,
    DateOnly EndLocalExclusive);

public static class TelegramPerformanceSummaryPolicy
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    public static TelegramPerformanceSummaryPeriod LatestCompleted(
        string notificationKind,
        string timeZoneId,
        DateTimeOffset now)
    {
        var zone = ResolveZone(timeZoneId);
        var localNow = TimeZoneInfo.ConvertTime(now, zone);
        var today = DateOnly.FromDateTime(localNow.DateTime);
        if (notificationKind == NotificationPreferenceKeys.DailySummary)
        {
            var deliveryTime = new TimeOnly(9, 0);
            var end = localNow.TimeOfDay >= deliveryTime.ToTimeSpan() ? today : today.AddDays(-1);
            return Create(notificationKind, end.AddDays(-1), end, zone);
        }
        if (notificationKind == NotificationPreferenceKeys.WeeklySummary)
        {
            var deliveryTime = new TimeOnly(9, 0);
            var daysSinceMonday = ((int)today.DayOfWeek + 6) % 7;
            var currentMonday = today.AddDays(-daysSinceMonday);
            var reachedThisWeekDelivery = daysSinceMonday > 0 || localNow.TimeOfDay >= deliveryTime.ToTimeSpan();
            var end = reachedThisWeekDelivery ? currentMonday : currentMonday.AddDays(-7);
            return Create(notificationKind, end.AddDays(-7), end, zone);
        }
        throw new ArgumentOutOfRangeException(nameof(notificationKind), "Yalnız günlük veya haftalık performans özeti oluşturulabilir.");
    }

    public static string FormatMessage(
        TelegramPerformanceSummaryPeriod period,
        PerformancePeriodDto summary)
    {
        var title = period.NotificationKind == NotificationPreferenceKeys.DailySummary
            ? "Alpheon günlük performans özeti"
            : "Alpheon haftalık performans özeti";
        var dateLabel = period.NotificationKind == NotificationPreferenceKeys.DailySummary
            ? period.StartLocal.ToString("dd.MM.yyyy", Turkish)
            : $"{period.StartLocal.ToString("dd.MM.yyyy", Turkish)}–{period.EndLocalExclusive.AddDays(-1).ToString("dd.MM.yyyy", Turkish)}";
        var asset = string.IsNullOrWhiteSpace(summary.SettlementAsset) ? "—" : summary.SettlementAsset.Trim().ToUpperInvariant();
        var lines = new List<string>
        {
            $"{title} · {dateLabel}",
            string.Empty,
            $"Net sonuç: {summary.NetPnl.ToString("+#,##0.00;-#,##0.00;0.00", Turkish)} {asset}",
            $"Kapanan işlem: {summary.ClosedTrades} · Tüm hareketler: {summary.Trades}",
            $"Ücret: {summary.Fees.ToString("#,##0.00", Turkish)} {asset} · Funding: {summary.Funding.ToString("+#,##0.00;-#,##0.00;0.00", Turkish)} {asset}",
            $"Dönem içi en yüksek düşüş: %{(summary.MaxDrawdown * 100m).ToString("0.00", Turkish)} · Açık pozisyon: {summary.OpenPositions}"
        };
        if (summary.SymbolContributions.Count > 0)
        {
            lines.Add(string.Empty);
            lines.Add("Coin katkısı:");
            foreach (var item in summary.SymbolContributions.Take(5))
                lines.Add($"• {item.Symbol}: {item.NetPnl.ToString("+#,##0.00;-#,##0.00;0.00", Turkish)} {asset}");
        }
        lines.Add(string.Empty);
        lines.Add("Bu özet paper işlem kayıtlarına dayanır; yatırım tavsiyesi veya getiri garantisi değildir.");
        return string.Join('\n', lines);
    }

    private static TelegramPerformanceSummaryPeriod Create(
        string kind,
        DateOnly start,
        DateOnly end,
        TimeZoneInfo zone)
    {
        var startUtc = ToUtc(start, zone);
        var endUtc = ToUtc(end, zone);
        var keyPrefix = kind == NotificationPreferenceKeys.DailySummary ? "daily" : "weekly";
        return new(kind, $"paper-performance:{keyPrefix}:{start:yyyyMMdd}", startUtc, endUtc, start, end);
    }

    private static DateTimeOffset ToUtc(DateOnly date, TimeZoneInfo zone)
    {
        var local = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(local)) local = local.AddHours(1);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone), TimeSpan.Zero);
    }

    private static TimeZoneInfo ResolveZone(string timeZoneId)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.Utc; }
        catch (InvalidTimeZoneException) { return TimeZoneInfo.Utc; }
    }
}
