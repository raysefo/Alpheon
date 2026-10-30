using System.Buffers.Binary;

namespace Alpheon.Domain;

public static class BacktestRandomSeedPolicy
{
    public static int Calculate(string holdoutCohortHash)
    {
        if (string.IsNullOrWhiteSpace(holdoutCohortHash) || holdoutCohortHash.Length != 64 ||
            !holdoutCohortHash.All(char.IsAsciiHexDigit))
            throw new ArgumentException("Geçerli bir holdout kohort hash'i gereklidir.", nameof(holdoutCohortHash));

        var bytes = Convert.FromHexString(holdoutCohortHash);
        var value = BinaryPrimitives.ReadUInt32BigEndian(bytes);
        return (int)(value % int.MaxValue) + 1;
    }
}
