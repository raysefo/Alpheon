using Alpheon.Infrastructure.Engine;
using System.Net;
using System.Net.Sockets;

namespace Alpheon.Tests;

public sealed class PythonEngineProcessHostedServiceTests
{
    [Fact]
    public void LaunchInfoUsesResolvedPathsAndKeepsApiKeyOutOfArguments()
    {
        var contentRoot = Path.Combine(Path.GetTempPath(), "alpheon-tests", "src", "Alpheon.Web");
        var options = new PythonEngineOptions
        {
            BaseUrl = "http://127.0.0.1:8765",
            ApiKey = "test-only-internal-api-key-123456",
            PythonExecutable = "python",
            ScriptPath = "../../dashboard.py",
            DatabasePath = "../../paper_v2.db",
            LogPath = "../../paper_bot.log",
            SuperviseWorker = true,
            RestartDelaySeconds = 17
        };

        var startInfo = PythonEngineProcessHostedService.CreateStartInfo(options, contentRoot);
        var arguments = startInfo.ArgumentList.ToArray();

        Assert.Equal(Path.GetFullPath(Path.Combine(contentRoot, "../../dashboard.py")), arguments[0]);
        Assert.Contains(Path.GetFullPath(Path.Combine(contentRoot, "../../paper_v2.db")), arguments);
        Assert.Contains(Path.GetFullPath(Path.Combine(contentRoot, "../../paper_bot.log")), arguments);
        Assert.Contains("--supervise", arguments);
        Assert.Contains("17", arguments);
        Assert.DoesNotContain(arguments, argument => argument.Contains(options.ApiKey, StringComparison.Ordinal));
        Assert.Equal(options.ApiKey, startInfo.Environment["ALPHEON_INTERNAL_API_KEY"]);
        Assert.False(startInfo.UseShellExecute);
        Assert.True(startInfo.CreateNoWindow);
        Assert.True(startInfo.RedirectStandardOutput);
        Assert.True(startInfo.RedirectStandardError);
    }

    [Fact]
    public void LaunchInfoCanLeaveWorkerSupervisionDisabled()
    {
        var options = new PythonEngineOptions
        {
            BaseUrl = "http://127.0.0.1:9876",
            ApiKey = "test-only-internal-api-key-123456",
            SuperviseWorker = false
        };

        var startInfo = PythonEngineProcessHostedService.CreateStartInfo(options, Path.GetTempPath());

        Assert.DoesNotContain("--supervise", startInfo.ArgumentList);
        Assert.Contains("9876", startInfo.ArgumentList);
    }

    [Fact]
    public async Task TcpProbeDistinguishesOccupiedPortFromUnreachableEndpoint()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var occupiedPort = ((IPEndPoint)listener.LocalEndpoint).Port;

        var occupied = await PythonEngineProcessHostedService.IsTcpEndpointOccupiedAsync(
            new Uri($"http://127.0.0.1:{occupiedPort}"), CancellationToken.None);

        listener.Stop();
        var unreachable = await PythonEngineProcessHostedService.IsTcpEndpointOccupiedAsync(
            new Uri($"http://127.0.0.1:{occupiedPort}"), CancellationToken.None);

        Assert.True(occupied);
        Assert.False(unreachable);
    }
}
