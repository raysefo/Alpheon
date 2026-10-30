using Alpheon.Application;

namespace Alpheon.Tests;

public sealed class AuditTrailPagingTests
{
    [Theory]
    [InlineData(-5, 1, 0, 1, 10)]
    [InlineData(99, 500, 201, 3, 100)]
    [InlineData(2, 25, 51, 2, 25)]
    public void Normalize_BoundsPageAndPageSize(
        int page,
        int pageSize,
        int totalCount,
        int expectedPage,
        int expectedPageSize)
    {
        Assert.Equal((expectedPage, expectedPageSize), AuditTrailPaging.Normalize(page, pageSize, totalCount));
    }

    [Theory]
    [InlineData(AuditResultFilter.Succeeded, "SUCCEEDED")]
    [InlineData(AuditResultFilter.Pending, "PENDING")]
    [InlineData(AuditResultFilter.Attention, "ATTENTION")]
    [InlineData(AuditResultFilter.Blocked, "BLOCKED")]
    [InlineData(AuditResultFilter.Rejected, "REJECTED")]
    [InlineData(AuditResultFilter.Failed, "FAILED")]
    public void ResultCode_MapsOnlyKnownFilters(AuditResultFilter filter, string expected) =>
        Assert.Equal(expected, AuditTrailPaging.ResultCode(filter));

    [Fact]
    public void Page_ReportsNavigationFromServerTotal()
    {
        var page = new AuditTrailPage([], 51, 2, 25);

        Assert.Equal(3, page.TotalPages);
        Assert.True(page.HasPrevious);
        Assert.True(page.HasNext);
    }
}
