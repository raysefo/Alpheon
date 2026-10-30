using System.Text.Json;
using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Persistence;
using Alpheon.Infrastructure.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Alpheon.Tests;

public sealed class PaymentWebhookSqlTests
{
    [LocalSqlFact]
    public async Task PaidRenewals_AdvanceExactlyOnePeriod_AndRecoverAfterReconciliation()
    {
        var connectionString = new SqlConnectionStringBuilder
        {
            DataSource = "localhost",
            InitialCatalog = "AlpheonRenewalTest_" + Guid.NewGuid().ToString("N"),
            IntegratedSecurity = true,
            TrustServerCertificate = true
        }.ConnectionString;
        var services = new ServiceCollection();
        services.Configure<IdentityOptions>(options => options.Stores.SchemaVersion = IdentitySchemaVersions.Version3);
        services.AddSingleton<ICurrentWorkspace, CurrentWorkspace>();
        services.AddDbContextFactory<ApplicationDbContext>(options =>
            options.UseSqlServer(connectionString, sql => sql.EnableRetryOnFailure()));
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        await using var db = await factory.CreateDbContextAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = timeout.Token;

        try
        {
            await db.Database.EnsureCreatedAsync(token);
            var plan = await db.SubscriptionPlans.SingleAsync(item => item.Code == "ANALYSIS", token);
            var monthly = await db.PlanPrices.SingleAsync(
                item => item.SubscriptionPlanId == plan.Id && item.Interval == BillingInterval.Monthly, token);
            var yearly = await db.PlanPrices.SingleAsync(
                item => item.SubscriptionPlanId == plan.Id && item.Interval == BillingInterval.Yearly, token);
            var workspace = new Workspace { Name = "Renewal test", Slug = "renewal-test" };
            var start = DateTimeOffset.UtcNow;
            var subscription = new WorkspaceSubscription
            {
                WorkspaceId = workspace.Id,
                SubscriptionPlanId = plan.Id,
                PlanPriceId = monthly.Id,
                State = SubscriptionState.Active,
                PeriodStart = start,
                PeriodEnd = start.AddMonths(1),
                ProviderSubscriptionReference = "sub-sensitive"
            };
            db.Workspaces.Add(workspace);
            db.WorkspaceSubscriptions.Add(subscription);
            monthly.ProviderPlanReference = "monthly"; yearly.ProviderPlanReference = "yearly";
            await db.SaveChangesAsync(token);
            var gateway = new AcceptingGateway();
            var processor = new PaymentWebhookProcessor(factory, gateway);
            var reconciliation = new PaymentReconciliationService(factory);
            var eventClock = DateTimeOffset.UtcNow;

            gateway.Order = new("sub-sensitive", "monthly", "order-sensitive", "SUCCESS", start, start.AddMonths(1), monthly.Amount, "TRY");
            // Checkout activation already opened the first period.
            Assert.True(await processor.ProcessAsync(Payload("subscription.order.success", "initial", start), "valid", token));
            db.ChangeTracker.Clear();
            var current = await ReadAsync();
            Assert.Equal(start, current.PeriodStart);
            Assert.Equal(start.AddMonths(1), current.PeriodEnd);

            var boundary = DateTimeOffset.UtcNow.AddMinutes(-1);
            current.PeriodStart = boundary.AddMonths(-1);
            current.PeriodEnd = boundary;
            await db.SaveChangesAsync(token);
            gateway.Order = new("sub-sensitive", "monthly", "order-sensitive", "SUCCESS", boundary, boundary.AddMonths(1), monthly.Amount, "TRY");
            var renewal = Payload("subscription.order.success", "renewal-one", eventClock.AddSeconds(1));
            Assert.True(await processor.ProcessAsync(renewal, "valid", token));
            db.ChangeTracker.Clear();
            current = await ReadAsync();
            Assert.Equal(boundary, current.PeriodStart);
            Assert.Equal(boundary.AddMonths(1), current.PeriodEnd);

            // A retry, plus a second distinct success around the same boundary, cannot add a second month.
            Assert.True(await processor.ProcessAsync(renewal, "valid", token));
            Assert.True(await processor.ProcessAsync(Payload("subscription.order.success", "same-period", eventClock.AddSeconds(2)), "valid", token));
            db.ChangeTracker.Clear();
            current = await ReadAsync();
            Assert.Equal(boundary.AddMonths(1), current.PeriodEnd);

            // A failed renewal followed by a successful retry clears grace and opens its paid period.
            var secondBoundary = DateTimeOffset.UtcNow.AddMinutes(-1);
            current.PeriodEnd = secondBoundary;
            current.PeriodStart = secondBoundary.AddMonths(-1);
            await db.SaveChangesAsync(token);
            gateway.Order = new("sub-sensitive", "monthly", "order-sensitive", "SUCCESS", secondBoundary, secondBoundary.AddMonths(1), monthly.Amount, "TRY");
            Assert.True(await processor.ProcessAsync(Payload("subscription.order.failure", "renewal-failed", eventClock.AddSeconds(3)), "valid", token));
            db.ChangeTracker.Clear();
            Assert.Equal(SubscriptionState.PastDue, (await ReadAsync()).State);
            Assert.True(await processor.ProcessAsync(Payload("subscription.order.success", "renewal-recovered", eventClock.AddSeconds(4)), "valid", token));
            db.ChangeTracker.Clear();
            current = await ReadAsync();
            Assert.Equal(SubscriptionState.Active, current.State);
            Assert.Null(current.GraceEndsAt);
            Assert.Equal(secondBoundary.AddMonths(1), current.PeriodEnd);

            // Reconciliation may run before the provider delivers a valid renewal success.
            var thirdBoundary = DateTimeOffset.UtcNow.AddMinutes(-1);
            current.PeriodEnd = thirdBoundary;
            current.PeriodStart = thirdBoundary.AddMonths(-1);
            await db.SaveChangesAsync(token);
            await reconciliation.ReconcileAsync(token);
            db.ChangeTracker.Clear();
            Assert.Equal(SubscriptionState.Expired, (await ReadAsync()).State);
            gateway.Order = new("sub-sensitive", "monthly", "order-sensitive", "SUCCESS", thirdBoundary, thirdBoundary.AddMonths(1), monthly.Amount, "TRY");
            Assert.True(await processor.ProcessAsync(Payload("subscription.order.success", "late-renewal", eventClock.AddSeconds(5)), "valid", token));
            db.ChangeTracker.Clear();
            current = await ReadAsync();
            Assert.Equal(SubscriptionState.Active, current.State);
            Assert.Equal(thirdBoundary.AddMonths(1), current.PeriodEnd);
            await reconciliation.ReconcileAsync(token);
            db.ChangeTracker.Clear();
            Assert.Equal(SubscriptionState.Active, (await ReadAsync()).State);

            // Billing interval comes from the paid price.
            current = await ReadAsync();
            var yearlyBoundary = DateTimeOffset.UtcNow.AddMinutes(-1);
            current.PlanPriceId = yearly.Id;
            current.PeriodStart = yearlyBoundary.AddYears(-1);
            current.PeriodEnd = yearlyBoundary;
            await db.SaveChangesAsync(token);
            gateway.Order = new("sub-sensitive", "yearly", "order-sensitive", "SUCCESS", yearlyBoundary, yearlyBoundary.AddYears(1), yearly.Amount, "TRY");
            Assert.True(await processor.ProcessAsync(Payload("subscription.order.success", "yearly-renewal", eventClock.AddSeconds(6)), "valid", token));
            db.ChangeTracker.Clear();
            Assert.Equal(yearlyBoundary.AddYears(1), (await ReadAsync()).PeriodEnd);

            // The provider order confirms the target price and exact dates.
            var targetPlan = await db.SubscriptionPlans.SingleAsync(item => item.Code == "PRO", token);
            var targetPrice = await db.PlanPrices.SingleAsync(
                item => item.SubscriptionPlanId == targetPlan.Id && item.Interval == BillingInterval.Monthly, token);
            targetPrice.ProviderPlanReference = "target";
            current = await ReadAsync();
            var changeBoundary = DateTimeOffset.UtcNow.AddMinutes(-1);
            current.PlanPriceId = monthly.Id;
            current.State = SubscriptionState.CancelAtPeriodEnd;
            current.PendingPlanPriceId = targetPrice.Id;
            current.PendingProviderSubscriptionReference = "sub-upgraded";
            current.PeriodStart = changeBoundary.AddMonths(-1);
            current.PeriodEnd = changeBoundary;
            await db.SaveChangesAsync(token);
            gateway.Order = new("sub-upgraded", "target", "order-sensitive", "SUCCESS", changeBoundary, changeBoundary.AddMonths(1), targetPrice.Amount, "TRY");
            Assert.True(await processor.ProcessAsync(Payload("subscription.order.success", "plan-change-renewal", eventClock.AddSeconds(7), "sub-upgraded"), "valid", token));
            db.ChangeTracker.Clear();
            current = await ReadAsync();
            Assert.Equal(changeBoundary.AddMonths(1), current.PeriodEnd);
            Assert.Null(current.PendingPlanPriceId);
            await reconciliation.ReconcileAsync(token);
            db.ChangeTracker.Clear();
            current = await ReadAsync();
            Assert.Equal(targetPlan.Id, current.SubscriptionPlanId);
            Assert.Equal(targetPrice.Id, current.PlanPriceId);
            Assert.Equal("sub-upgraded", current.ProviderSubscriptionReference);
            Assert.Null(current.PendingProviderSubscriptionReference);
            Assert.Null(current.PendingPlanPriceId);
            Assert.Equal(changeBoundary.AddMonths(1), current.PeriodEnd);

            Task<WorkspaceSubscription> ReadAsync() => db.WorkspaceSubscriptions.IgnoreQueryFilters()
                .SingleAsync(item => item.Id == subscription.Id, token);
        }
        finally
        {
            await db.Database.EnsureDeletedAsync(CancellationToken.None);
        }
    }

    [LocalSqlFact]
    public async Task OfficialSubscriptionEvents_AreOrderedIdempotentAuditedAndReferenceSafe()
    {
        var databaseName = "AlpheonPaymentWebhookTest_" + Guid.NewGuid().ToString("N");
        var connectionString = new SqlConnectionStringBuilder
        {
            DataSource = "localhost",
            InitialCatalog = databaseName,
            IntegratedSecurity = true,
            TrustServerCertificate = true
        }.ConnectionString;
        var services = new ServiceCollection();
        services.Configure<IdentityOptions>(options => options.Stores.SchemaVersion = IdentitySchemaVersions.Version3);
        services.AddSingleton<ICurrentWorkspace, CurrentWorkspace>();
        services.AddDbContextFactory<ApplicationDbContext>(options =>
            options.UseSqlServer(connectionString, sql => sql.EnableRetryOnFailure()));
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        await using var db = await factory.CreateDbContextAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var cancellationToken = timeout.Token;

        try
        {
            await db.Database.EnsureCreatedAsync(cancellationToken);
            var plan = await db.SubscriptionPlans.SingleAsync(item => item.Code == "ANALYSIS", cancellationToken);
            var price = await db.PlanPrices.SingleAsync(item => item.SubscriptionPlanId == plan.Id && item.Interval == BillingInterval.Monthly, cancellationToken);
            price.ProviderPlanReference = "monthly";
            var workspace = new Workspace { Name = "Webhook test", Slug = "webhook-test" };
            var subscription = new WorkspaceSubscription
            {
                WorkspaceId = workspace.Id,
                SubscriptionPlanId = plan.Id,
                PlanPriceId = price.Id,
                State = SubscriptionState.Active,
                PeriodStart = DateTimeOffset.UtcNow.AddDays(-1),
                PeriodEnd = DateTimeOffset.UtcNow.AddMonths(1),
                ProviderSubscriptionReference = "sub-sensitive"
            };
            db.Workspaces.Add(workspace);
            db.WorkspaceSubscriptions.Add(subscription);
            await db.SaveChangesAsync(cancellationToken);

            var gateway = new AcceptingGateway();
            var processor = new PaymentWebhookProcessor(factory, gateway);
            gateway.Order = new("sub-sensitive", "monthly", "order-sensitive", "SUCCESS", subscription.PeriodStart, subscription.PeriodEnd, price.Amount, "TRY");
            var baseTime = DateTimeOffset.UtcNow;
            var failure = Payload("subscription.order.failure", "failure-event-sensitive", baseTime.AddSeconds(2));
            Assert.True(await processor.ProcessAsync(failure, "valid", cancellationToken));
            db.ChangeTracker.Clear();
            var afterFailure = await SubscriptionAsync();
            Assert.Equal(SubscriptionState.PastDue, afterFailure.State);
            Assert.NotNull(afterFailure.GraceEndsAt);

            var olderSuccess = Payload("subscription.order.success", "older-event-sensitive", baseTime);
            Assert.True(await processor.ProcessAsync(olderSuccess, "valid", cancellationToken));
            db.ChangeTracker.Clear();
            Assert.Equal(SubscriptionState.PastDue, (await SubscriptionAsync()).State);

            Assert.True(await processor.ProcessAsync(failure, "valid", cancellationToken));
            using (var retryDocument = JsonDocument.Parse(failure))
            {
                var formattedRetry = JsonSerializer.Serialize(retryDocument.RootElement,
                    new JsonSerializerOptions { WriteIndented = true });
                Assert.True(await processor.ProcessAsync(formattedRetry, "valid", cancellationToken));
            }
            var changedDuplicate = failure.Replace("order-sensitive", "changed-sensitive", StringComparison.Ordinal);
            Assert.False(await processor.ProcessAsync(changedDuplicate, "valid", cancellationToken));

            var newerSuccess = Payload("subscription.order.success", "newer-event-sensitive", baseTime.AddSeconds(4));
            Assert.True(await processor.ProcessAsync(newerSuccess, "valid", cancellationToken));
            db.ChangeTracker.Clear();
            var afterRecovery = await SubscriptionAsync();
            Assert.Equal(SubscriptionState.Active, afterRecovery.State);
            Assert.Null(afterRecovery.GraceEndsAt);
            Assert.Equal(baseTime.AddSeconds(4).ToUnixTimeMilliseconds(), afterRecovery.LastProviderEventTime?.ToUnixTimeMilliseconds());

            var concurrent = Payload("subscription.order.failure", "concurrent-event-sensitive", baseTime.AddSeconds(5));
            var concurrentResults = await Task.WhenAll(
                processor.ProcessAsync(concurrent, "valid", cancellationToken),
                processor.ProcessAsync(concurrent, "valid", cancellationToken));
            Assert.All(concurrentResults, Assert.True);

            var future = Payload("subscription.order.failure", "future-event-sensitive", DateTimeOffset.UtcNow.AddMinutes(10));
            Assert.False(await processor.ProcessAsync(future, "valid", cancellationToken));
            Assert.False(await processor.ProcessAsync("not-json", "valid", cancellationToken));

            db.ChangeTracker.Clear();
            var cancelled = await SubscriptionAsync();
            cancelled.State = SubscriptionState.Cancelled;
            await db.SaveChangesAsync(cancellationToken);
            db.ChangeTracker.Clear();
            Assert.True(await processor.ProcessAsync(
                Payload("subscription.order.success", "cancelled-event-sensitive", baseTime.AddSeconds(6)),
                "valid", cancellationToken));
            db.ChangeTracker.Clear();
            Assert.Equal(SubscriptionState.Cancelled, (await SubscriptionAsync()).State);

            var ambiguousWorkspace = new Workspace { Name = "Ambiguous webhook", Slug = "ambiguous-webhook" };
            db.Workspaces.Add(ambiguousWorkspace);
            db.WorkspaceSubscriptions.Add(new WorkspaceSubscription
            {
                WorkspaceId = ambiguousWorkspace.Id,
                SubscriptionPlanId = plan.Id,
                PlanPriceId = price.Id,
                State = SubscriptionState.Active,
                PeriodStart = baseTime,
                PeriodEnd = baseTime.AddMonths(1),
                ProviderSubscriptionReference = "sub-sensitive"
            });
            await db.SaveChangesAsync(cancellationToken);
            Assert.False(await processor.ProcessAsync(
                Payload("subscription.order.success", "ambiguous-event-sensitive", baseTime.AddSeconds(7)),
                "valid", cancellationToken));

            Assert.Equal(5, await db.PaymentProviderEvents.CountAsync(cancellationToken));
            Assert.Equal(5, await db.AuditLogs.IgnoreQueryFilters()
                .CountAsync(item => item.WorkspaceId == workspace.Id && item.Action.StartsWith("billing.webhook."), cancellationToken));
            Assert.Equal(2, await db.AuditLogs.IgnoreQueryFilters()
                .CountAsync(item => item.Action == "billing.webhook.stale" && item.ResultCode == "ATTENTION", cancellationToken));
            Assert.Equal(2, await db.AuditLogs.IgnoreQueryFilters()
                .CountAsync(item => item.Action == "billing.webhook.subscription.failed" && item.ResultCode == "FAILED", cancellationToken));

            var auditJson = string.Join('\n', await db.AuditLogs.IgnoreQueryFilters()
                .Where(item => item.WorkspaceId == workspace.Id)
                .Select(item => item.DetailJson ?? string.Empty).ToListAsync(cancellationToken));
            Assert.DoesNotContain("sub-sensitive", auditJson, StringComparison.Ordinal);
            Assert.DoesNotContain("order-sensitive", auditJson, StringComparison.Ordinal);
            Assert.DoesNotContain("customer-sensitive", auditJson, StringComparison.Ordinal);
            Assert.DoesNotContain("event-sensitive", auditJson, StringComparison.Ordinal);

            Task<WorkspaceSubscription> SubscriptionAsync() => db.WorkspaceSubscriptions.IgnoreQueryFilters()
                .SingleAsync(item => item.Id == subscription.Id, cancellationToken);
        }
        finally
        {
            await db.Database.EnsureDeletedAsync(CancellationToken.None);
        }
    }

    private static string Payload(string eventType, string eventReference, DateTimeOffset eventTime, string subscriptionReference = "sub-sensitive") =>
        JsonSerializer.Serialize(new
        {
            orderReferenceCode = "order-sensitive",
            customerReferenceCode = "customer-sensitive",
            subscriptionReferenceCode = subscriptionReference,
            iyziReferenceCode = eventReference,
            iyziEventType = eventType,
            iyziEventTime = eventTime.ToUnixTimeMilliseconds()
        });

    private sealed class AcceptingGateway : IPaymentGateway
    {
        public bool IsConfigured => true;
        public ProviderSubscriptionOrder? Order; private string status = "SUCCESS";
        public Task<ProviderSubscriptionOrder?> GetSubscriptionOrderAsync(string reference, string order, CancellationToken cancellationToken = default) => Task.FromResult(Order is null ? null : Order with { Status = status });
        public Task<CheckoutStartResult> StartSubscriptionAsync(Workspace workspace, PlanPrice price, BillingCustomer customer,
            string callbackUrl, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<PaymentCompletionResult> VerifyCheckoutAsync(string token, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<PlanChangeResult> ScheduleNextPeriodPlanChangeAsync(string providerSubscriptionReference,
            string providerPlanReference, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public bool VerifyWebhookSignature(string payload, string signature) { if (signature != "valid") return false; try { using var json = JsonDocument.Parse(payload); status = json.RootElement.GetProperty("iyziEventType").GetString() == "subscription.order.success" ? "SUCCESS" : "FAILED"; } catch (JsonException) { return false; } return true; }
    }
}
