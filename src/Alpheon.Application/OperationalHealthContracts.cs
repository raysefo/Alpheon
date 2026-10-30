namespace Alpheon.Application;

public enum OperationalHealthLevel
{
    Healthy,
    Attention,
    Critical,
    NotConfigured
}

public sealed record OperationalHealthItem(
    string Key,
    string Label,
    OperationalHealthLevel Level,
    string Summary,
    DateTimeOffset? LastObservedAt,
    string? ActionHref = null,
    string? ActionLabel = null);

public sealed record WorkspaceOperationalHealthSummary(
    OperationalHealthLevel OverallLevel,
    DateTimeOffset GeneratedAt,
    IReadOnlyList<OperationalHealthItem> Items);

public interface IOperationalHealthService
{
    Task<WorkspaceOperationalHealthSummary> GetAsync(
        Guid workspaceId,
        string userId,
        CancellationToken cancellationToken = default);
}

public static class OperationalHealthPolicy
{
    public static OperationalHealthLevel Overall(IEnumerable<OperationalHealthLevel> levels)
    {
        var material = levels.Where(x => x != OperationalHealthLevel.NotConfigured).ToArray();
        if (material.Contains(OperationalHealthLevel.Critical)) return OperationalHealthLevel.Critical;
        if (material.Contains(OperationalHealthLevel.Attention)) return OperationalHealthLevel.Attention;
        return OperationalHealthLevel.Healthy;
    }

    public static OperationalHealthLevel Freshness(DateTimeOffset? observedAt, DateTimeOffset now, TimeSpan attentionAfter, TimeSpan criticalAfter)
    {
        if (observedAt is null) return OperationalHealthLevel.Critical;
        var age = now - observedAt.Value;
        if (age >= criticalAfter) return OperationalHealthLevel.Critical;
        if (age >= attentionAfter) return OperationalHealthLevel.Attention;
        return OperationalHealthLevel.Healthy;
    }
}
