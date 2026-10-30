using Alpheon.Contracts;

namespace Alpheon.Web.Components;

public sealed record ChartBookmarkRequest(Guid? Id, long Time, string Title, string Note, string? Revision);
public sealed record ChartBookmarkResult(bool Succeeded, string Message, MarketFlowBookmarks? State = null, bool Stale = false, bool UnknownOutcome = false);
