using Alpheon.Domain;

namespace Alpheon.Tests;

public sealed class InstrumentCatalogVisibilityPolicyTests
{
    [Theory]
    [InlineData(InstrumentStatus.Active, false, true)]
    [InlineData(InstrumentStatus.Suspended, false, false)]
    [InlineData(InstrumentStatus.Delisted, false, false)]
    [InlineData(InstrumentStatus.Suspended, true, true)]
    [InlineData(InstrumentStatus.Delisted, true, true)]
    public void Include_SeparatesSelectableCatalogFromAvailabilityExplanation(
        InstrumentStatus status, bool includeUnavailable, bool expected) =>
        Assert.Equal(expected, InstrumentCatalogVisibilityPolicy.Include(status, includeUnavailable));

    [Theory]
    [InlineData(InstrumentStatus.Active, true)]
    [InlineData(InstrumentStatus.Suspended, false)]
    [InlineData(InstrumentStatus.Delisted, false)]
    public void CanSelect_FailsClosedForUnavailableInstrument(InstrumentStatus status, bool expected) =>
        Assert.Equal(expected, InstrumentCatalogVisibilityPolicy.CanSelect(status));
}
