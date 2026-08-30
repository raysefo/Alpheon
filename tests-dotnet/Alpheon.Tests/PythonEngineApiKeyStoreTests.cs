using Alpheon.Infrastructure.Engine;

namespace Alpheon.Tests;

public sealed class PythonEngineApiKeyStoreTests
{
    [Fact]
    public void ConfigurePersistsGeneratedKeyAcrossApplicationRestarts()
    {
        var root = Path.Combine(Path.GetTempPath(), "alpheon-key-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var first = new PythonEngineOptions { AutoStart = true };
            var second = new PythonEngineOptions { AutoStart = true };

            PythonEngineApiKeyStore.Configure(first, root, environmentApiKey: string.Empty);
            PythonEngineApiKeyStore.Configure(second, root, environmentApiKey: string.Empty);

            Assert.Equal(64, first.ApiKey.Length);
            Assert.Equal(first.ApiKey, second.ApiKey);
            Assert.Equal(first.ApiKey, File.ReadAllText(Path.Combine(root, first.ApiKeyFilePath)));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ConfigurePreservesExplicitConfiguration()
    {
        var options = new PythonEngineOptions
        {
            AutoStart = true,
            ApiKey = "configured-key-12345678901234567890"
        };

        PythonEngineApiKeyStore.Configure(options, Path.GetTempPath(), "environment-key-12345678901234567890");

        Assert.Equal("configured-key-12345678901234567890", options.ApiKey);
    }
}
