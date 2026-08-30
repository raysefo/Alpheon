using System.Globalization;

namespace Alpheon.Web;

public static class Formatters
{
    private static readonly TimeZoneInfo Istanbul = ResolveIstanbul();
    public static string Date(DateTimeOffset? value) => value is null ? "—" : TimeZoneInfo.ConvertTime(value.Value, Istanbul).ToString("dd.MM.yyyy", CultureInfo.GetCultureInfo("tr-TR"));
    public static string DateTime(DateTimeOffset? value) => value is null ? "—" : TimeZoneInfo.ConvertTime(value.Value, Istanbul).ToString("dd.MM.yyyy HH:mm", CultureInfo.GetCultureInfo("tr-TR"));
    public static string Money(decimal value) => value.ToString("N2", CultureInfo.GetCultureInfo("tr-TR")) + " USDT";
    public static string Number(decimal value, int digits = 2) => value.ToString($"N{digits}", CultureInfo.GetCultureInfo("tr-TR"));
    public static string Percent(decimal value) => "%" + (value * 100).ToString("N2", CultureInfo.GetCultureInfo("tr-TR"));
    private static TimeZoneInfo ResolveIstanbul()
    {
        foreach (var id in new[] { "Europe/Istanbul", "Turkey Standard Time" })
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); } catch (TimeZoneNotFoundException) { }
        return TimeZoneInfo.Utc;
    }
}
