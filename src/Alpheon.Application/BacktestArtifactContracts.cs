namespace Alpheon.Application;

/// <summary>The caller owns Content and must dispose it; HTTP file results take ownership.</summary>
public sealed record BacktestArtifactFile(Stream Content, string DownloadName, string ContentType, long Length);

public interface IBacktestArtifactService
{
    Task<BacktestArtifactFile> ResolveAsync(
        Guid workspaceId,
        string userId,
        Guid runId,
        string fileName,
        CancellationToken cancellationToken = default);
}

public interface IBacktestPdfReportService
{
    Task<BacktestArtifactFile> GenerateAsync(
        Guid workspaceId,
        string userId,
        Guid runId,
        CancellationToken cancellationToken = default);
}

public sealed record BacktestArtifactRule(string FileName, string ContentType, long MaximumBytes, bool RequiresLedgerHash);

public static class BacktestArtifactPolicy
{
    private static readonly IReadOnlyDictionary<string, BacktestArtifactRule> Rules =
        new Dictionary<string, BacktestArtifactRule>(StringComparer.OrdinalIgnoreCase)
        {
            ["result.json"] = new("result.json", "application/json; charset=utf-8", 10 * 1024 * 1024, false),
            ["trades.csv"] = new("trades.csv", "text/csv; charset=utf-8", 100 * 1024 * 1024, true),
            ["equity.csv"] = new("equity.csv", "text/csv; charset=utf-8", 100 * 1024 * 1024, false),
            ["signals.csv"] = new("signals.csv", "text/csv; charset=utf-8", 250 * 1024 * 1024, true),
            ["holdout-trades.csv"] = new("holdout-trades.csv", "text/csv; charset=utf-8", 100 * 1024 * 1024, false),
            ["holdout-equity.csv"] = new("holdout-equity.csv", "text/csv; charset=utf-8", 100 * 1024 * 1024, false),
            ["holdout-signals.csv"] = new("holdout-signals.csv", "text/csv; charset=utf-8", 250 * 1024 * 1024, false)
        };

    public static bool TryResolve(string? fileName, out BacktestArtifactRule? rule)
    {
        rule = null;
        if (string.IsNullOrWhiteSpace(fileName) || Path.GetFileName(fileName) != fileName) return false;
        return Rules.TryGetValue(fileName, out rule);
    }

    public static bool IsWithinJobDirectory(string jobDirectory, string candidatePath)
    {
        var directory = Path.GetFullPath(jobDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var candidate = Path.GetFullPath(candidatePath);
        return string.Equals(Path.GetDirectoryName(candidate), directory, StringComparison.OrdinalIgnoreCase);
    }
}
