using System.Diagnostics;
using Alpheon.Infrastructure.Engine;

namespace Alpheon.Tests;

public sealed class AuditWriterContractTests
{
    [Fact]
    public void Correlation_uses_current_trace_id_when_available()
    {
        using var activity = new Activity("audit-test").Start();

        Assert.Equal(activity.TraceId.ToString(), AuditWriter.ResolveCorrelationId(activity));
    }

    [Fact]
    public void Correlation_falls_back_to_unique_opaque_identifier()
    {
        var first = AuditWriter.ResolveCorrelationId(null);
        var second = AuditWriter.ResolveCorrelationId(null);

        Assert.Equal(32, first.Length);
        Assert.NotEqual(first, second);
        Assert.True(Guid.TryParseExact(first, "N", out _));
    }

    [Theory]
    [InlineData("strategy.created", "SUCCEEDED")]
    [InlineData("deployment.testnet.blocked", "BLOCKED")]
    [InlineData("testnet.order.rejected", "REJECTED")]
    [InlineData("testnet.order.reconciliation_required", "ATTENTION")]
    [InlineData("testnet.reconciliation.difference", "ATTENTION")]
    [InlineData("billing.checkout.failed", "FAILED")]
    [InlineData("backtest.queued", "PENDING")]
    [InlineData("backtest.started", "PENDING")]
    [InlineData("backtest.succeeded", "SUCCEEDED")]
    [InlineData("backtest.failed", "FAILED")]
    [InlineData("billing.webhook.subscription.failed", "FAILED")]
    [InlineData("billing.webhook.stale", "ATTENTION")]
    [InlineData("billing.plan-change.requested", "PENDING")]
    [InlineData("billing.plan-change.failed", "FAILED")]
    [InlineData("billing.plan-change.awaiting-renewal", "ATTENTION")]
    [InlineData("billing.plan-change.uncertain", "ATTENTION")]
    public void Result_code_is_explicit_and_queryable(string action, string expected) =>
        Assert.Equal(expected, AuditWriter.ResultCodeFor(action));
}
