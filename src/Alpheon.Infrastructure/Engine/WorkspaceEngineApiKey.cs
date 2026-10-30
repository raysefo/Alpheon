using System.Security.Cryptography;
using System.Text;

namespace Alpheon.Infrastructure.Engine;

internal static class WorkspaceEngineApiKey
{
    private const string Context = "alpheon-workspace-engine-v1";

    public static string Derive(string masterKey, Guid workspaceId, Guid engineInstanceId)
    {
        if (string.IsNullOrWhiteSpace(masterKey) || masterKey.Length < 24)
            throw new InvalidOperationException("Paper motor ana anahtarı güvenli uzunlukta değil.");
        if (workspaceId == Guid.Empty)
            throw new ArgumentException("Çalışma alanı zorunludur.", nameof(workspaceId));
        if (engineInstanceId == Guid.Empty)
            throw new ArgumentException("Motor kimliği zorunludur.", nameof(engineInstanceId));

        var binding = Encoding.UTF8.GetBytes($"{Context}:{workspaceId:D}:{engineInstanceId:D}");
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(masterKey));
        return Convert.ToHexString(hmac.ComputeHash(binding)).ToLowerInvariant();
    }
}
