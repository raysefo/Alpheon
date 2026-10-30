using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Alpheon.Tests;

public sealed class ParameterDefinitionContractTests
{
    [Fact]
    public void DailyLossHaltHours_IsAnExpertBacktestParameterWithSafeBounds()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer("Server=(localdb)\\MSSQLLocalDB;Database=AlpheonParameterContract;Trusted_Connection=True")
            .Options;
        using var db = new ApplicationDbContext(options, new CurrentWorkspace());
        var designTimeModel = db.GetService<IDesignTimeModel>().Model;
        var seed = Assert.Single(
            designTimeModel.FindEntityType(typeof(ParameterDefinition))!.GetSeedData(),
            item => Required<string>(item, nameof(ParameterDefinition.Key)) == "daily_loss_halt_hours");

        Assert.Equal(52, designTimeModel.FindEntityType(typeof(ParameterDefinition))!.GetSeedData().Count());
        Assert.Equal(ParameterDataType.Duration, Required<ParameterDataType>(seed, nameof(ParameterDefinition.DataType)));
        Assert.Equal(ParameterExposureTier.Expert, Required<ParameterExposureTier>(seed, nameof(ParameterDefinition.ExposureTier)));
        Assert.Equal(PlanFeature.StrategyLab, Required<PlanFeature>(seed, nameof(ParameterDefinition.RequiredPlanFeature)));
        Assert.Equal("24", Required<string>(seed, nameof(ParameterDefinition.DefaultValueJson)));
        Assert.Equal("12", Required<string>(seed, nameof(ParameterDefinition.MinimumValueJson)));
        Assert.Equal("48", Required<string>(seed, nameof(ParameterDefinition.MaximumValueJson)));
        Assert.Equal("1", Required<string>(seed, nameof(ParameterDefinition.StepValueJson)));
        Assert.Equal("saat", Required<string>(seed, nameof(ParameterDefinition.Unit)));
        Assert.True(Required<bool>(seed, nameof(ParameterDefinition.RequiresBacktest)));
    }

    private static T Required<T>(IDictionary<string, object?> values, string key) =>
        (T)(values[key] ?? throw new InvalidOperationException($"{key} seed değeri bulunamadı."));
}
