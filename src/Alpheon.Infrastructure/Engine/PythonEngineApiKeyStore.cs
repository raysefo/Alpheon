using System.Security.Cryptography;
using System.Text;

namespace Alpheon.Infrastructure.Engine;

internal static class PythonEngineApiKeyStore
{
    private const int MinimumKeyLength = 24;

    internal static void Configure(
        PythonEngineOptions options,
        string contentRootPath,
        string? environmentApiKey = null)
    {
        if (!string.IsNullOrWhiteSpace(options.ApiKey))
            return;

        environmentApiKey ??= Environment.GetEnvironmentVariable("ALPHEON_INTERNAL_API_KEY");
        if (!string.IsNullOrWhiteSpace(environmentApiKey))
        {
            options.ApiKey = Validate(environmentApiKey, "ALPHEON_INTERNAL_API_KEY");
            return;
        }

        if (!options.AutoStart)
            return;

        var keyPath = Path.GetFullPath(Path.IsPathRooted(options.ApiKeyFilePath)
            ? options.ApiKeyFilePath
            : Path.Combine(contentRootPath, options.ApiKeyFilePath));
        options.ApiKey = GetOrCreate(keyPath);
    }

    internal static string GetOrCreate(string keyPath)
    {
        if (File.Exists(keyPath))
            return Validate(File.ReadAllText(keyPath), keyPath);

        var directory = Path.GetDirectoryName(keyPath)
            ?? throw new InvalidOperationException("Python motor anahtar dizini çözümlenemedi.");
        Directory.CreateDirectory(directory);
        var generated = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        var temporaryPath = Path.Combine(directory, $".{Path.GetFileName(keyPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
            {
                writer.Write(generated);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            try
            {
                File.Move(temporaryPath, keyPath, overwrite: false);
            }
            catch (IOException) when (File.Exists(keyPath))
            {
                return Validate(File.ReadAllText(keyPath), keyPath);
            }

            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(keyPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            return generated;
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }

    private static string Validate(string value, string source)
    {
        var key = value.Trim();
        if (key.Length < MinimumKeyLength)
            throw new InvalidOperationException($"Python motor dahili anahtarı en az {MinimumKeyLength} karakter olmalıdır. Kaynak: {source}");
        return key;
    }
}
