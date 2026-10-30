namespace Alpheon.Web.Components;

public sealed record ChartPriceAlertRequest(string Symbol, decimal Price, Alpheon.Domain.PriceAlertDirection Direction, bool Telegram);
public sealed record ChartPriceAlertUpdateRequest(Guid Id, DateTimeOffset Revision, string Symbol, decimal Price, Alpheon.Domain.PriceAlertDirection Direction, bool Telegram);
public sealed record ChartPriceAlertResult(bool Succeeded, string Message, bool UnknownOutcome = false, bool Stale = false);
