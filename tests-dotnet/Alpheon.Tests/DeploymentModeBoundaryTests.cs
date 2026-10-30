using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Services;

namespace Alpheon.Tests;

public sealed class DeploymentModeBoundaryTests
{
    [Theory]
    [InlineData(-1)]
    [InlineData(3)]
    [InlineData(int.MaxValue)]
    public async Task UnknownModeIsRejectedBeforeAccessingAnyDependency(int mode)
    {
        var service = new StrategyOperationsService(null!, null!, null!);
        var command = new CreateDeploymentCommand(Guid.NewGuid(), "fixture", "Fixture", Guid.NewGuid(), Guid.NewGuid(), (DeploymentMode)mode);
        var error = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.CreateDeploymentAsync(command));
        Assert.Equal("Mode", error.ParamName);
    }

    [Fact]
    public async Task LiveRemainsClosedBeforeAccessingAnyDependency()
    {
        var service = new StrategyOperationsService(null!, null!, null!);
        var command = new CreateDeploymentCommand(Guid.NewGuid(), "fixture", "Fixture", Guid.NewGuid(), Guid.NewGuid(), DeploymentMode.Live);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateDeploymentAsync(command));
        Assert.Contains("Canlı emir modu", error.Message);
    }
}
