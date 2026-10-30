namespace Alpheon.Application;

public static class BacktestArtifactRetentionPolicy
{
    public static DateTimeOffset RetainUntil(DateTimeOffset queuedAt, int retentionDays)
    {
        if (retentionDays is < 1 or > 3650)
            throw new ArgumentOutOfRangeException(nameof(retentionDays), "Artefakt saklama süresi 1 ile 3650 gün arasında olmalıdır.");
        return queuedAt.AddDays(retentionDays);
    }

    public static bool IsAvailable(DateTimeOffset? retainUntil, DateTimeOffset? deletedAt, DateTimeOffset now) =>
        deletedAt is null && retainUntil is not null && retainUntil > now;

    public static string ResolveJobDirectory(string configuredRoot, Guid workspaceId, Guid runId)
    {
        if (string.IsNullOrWhiteSpace(configuredRoot))
            throw new ArgumentException("Artefakt kök dizini boş olamaz.", nameof(configuredRoot));
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(configuredRoot));
        var volumeRoot = Path.TrimEndingDirectorySeparator(Path.GetPathRoot(root) ?? string.Empty);
        if (string.IsNullOrWhiteSpace(volumeRoot) || string.Equals(root, volumeRoot, PathComparison))
            throw new InvalidOperationException("Artefakt kök dizini disk kökü olamaz.");
        var workspaceDirectory = Path.GetFullPath(Path.Combine(root, workspaceId.ToString("N")));
        var jobDirectory = Path.GetFullPath(Path.Combine(workspaceDirectory, runId.ToString("N")));
        if (!string.Equals(Path.GetDirectoryName(workspaceDirectory), root, PathComparison) ||
            !string.Equals(Path.GetDirectoryName(jobDirectory), workspaceDirectory, PathComparison))
            throw new InvalidOperationException("Artefakt dizini güvenli kökün dışında çözümlendi.");
        return jobDirectory;
    }

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
}
