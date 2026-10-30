using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Persistence;
using Alpheon.Infrastructure.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Alpheon.Tests;

public sealed class PaymentReconciliationSqlTests
{
    [LocalSqlFact]
    public async Task ConcurrentCycles_ApplyConfirmedChange_GraceMissingRenewal_AndExpireOnce()
    {
        var databaseName = "AlpheonReconciliationTest_" + Guid.NewGuid().ToString("N");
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
            var analysis = await db.SubscriptionPlans.SingleAsync(plan => plan.Code == "ANALYSIS", cancellationToken);
            var professional = await db.SubscriptionPlans.SingleAsync(plan => plan.Code == "PRO", cancellationToken);
            var analysisMonthly = await db.PlanPrices.SingleAsync(
                price => price.SubscriptionPlanId == analysis.Id && price.Interval == BillingInterval.Monthly, cancellationToken);
            var professionalMonthly = await db.PlanPrices.SingleAsync(
                price => price.SubscriptionPlanId == professional.Id && price.Interval == BillingInterval.Monthly, cancellationToken);
            var now = DateTimeOffset.UtcNow;
            var boundary = now.AddMinutes(-1);

            var confirmedWorkspace = Workspace("confirmed");
            var awaitingWorkspace = Workspace("awaiting");
            var expiredWorkspace = Workspace("expired");
            db.Workspaces.AddRange(confirmedWorkspace, awaitingWorkspace, expiredWorkspace);
            var confirmed = Subscription(confirmedWorkspace.Id, professional, professionalMonthly, boundary);
            confirmed.PendingPlanPriceId = analysisMonthly.Id;
            confirmed.State = SubscriptionState.CancelAtPeriodEnd;
            confirmed.ProviderSubscriptionReference = "provider-confirmed";
            var awaiting = Subscription(awaitingWorkspace.Id, professional, professionalMonthly, boundary);
            awaiting.PendingPlanPriceId = analysisMonthly.Id;
            awaiting.State = SubscriptionState.CancelAtPeriodEnd;
            awaiting.ProviderSubscriptionReference = "provider-awaiting";
            var expired = Subscription(expiredWorkspace.Id, analysis, analysisMonthly, boundary);
            db.WorkspaceSubscriptions.AddRange(confirmed, awaiting, expired);
            db.PaymentProviderEvents.Add(new PaymentProviderEvent
            {
                EventKey = "confirmed-renewal",
                EventType = "subscription.order.success",
                PayloadHash = new string('a', 64),
                WorkspaceId = confirmedWorkspace.Id,
                WorkspaceSubscriptionId = confirmed.Id,
                ProviderEventTime = now,
                Applied = true,
                ProcessedAt = now
            });
            await db.SaveChangesAsync(cancellationToken);

            var service = new PaymentReconciliationService(factory);
            await Task.WhenAll(
                service.ReconcileAsync(cancellationToken),
                service.ReconcileAsync(cancellationToken));

            db.ChangeTracker.Clear();
            var applied = await db.WorkspaceSubscriptions.IgnoreQueryFilters().SingleAsync(x => x.Id == confirmed.Id, cancellationToken);
            Assert.Equal(SubscriptionState.PastDue, applied.State);
            Assert.Equal(professional.Id, applied.SubscriptionPlanId);
            Assert.Equal(professionalMonthly.Id, applied.PlanPriceId);
            Assert.Equal(analysisMonthly.Id, applied.PendingPlanPriceId);
            Assert.Equal(boundary.AddMonths(-1), applied.PeriodStart);
            Assert.Equal(boundary, applied.PeriodEnd);

            var waiting = await db.WorkspaceSubscriptions.IgnoreQueryFilters().SingleAsync(x => x.Id == awaiting.Id, cancellationToken);
            Assert.Equal(SubscriptionState.PastDue, waiting.State);
            Assert.Equal(analysisMonthly.Id, waiting.PendingPlanPriceId);
            Assert.True(waiting.GraceEndsAt > now.AddDays(2));
            Assert.True(SubscriptionEntitlementPolicy.IsEntitled(waiting, DateTimeOffset.UtcNow));

            Assert.Equal(SubscriptionState.Expired,
                (await db.WorkspaceSubscriptions.IgnoreQueryFilters().SingleAsync(x => x.Id == expired.Id, cancellationToken)).State);
            Assert.Equal(0, await AuditCountAsync(confirmedWorkspace.Id, "billing.plan-change.applied"));
            Assert.Equal(1, await AuditCountAsync(confirmedWorkspace.Id, "billing.plan-change.awaiting-renewal"));
            Assert.Equal(1, await AuditCountAsync(awaitingWorkspace.Id, "billing.plan-change.awaiting-renewal"));
            Assert.Equal(1, await AuditCountAsync(expiredWorkspace.Id, "billing.subscription.expired"));

            waiting.GraceEndsAt = DateTimeOffset.UtcNow.AddSeconds(-1);
            await db.SaveChangesAsync(cancellationToken);
            await service.ReconcileAsync(cancellationToken);
            db.ChangeTracker.Clear();
            Assert.Equal(SubscriptionState.Expired,
                (await db.WorkspaceSubscriptions.IgnoreQueryFilters().SingleAsync(x => x.Id == awaiting.Id, cancellationToken)).State);
            Assert.Equal(1, await AuditCountAsync(awaitingWorkspace.Id, "billing.subscription.expired"));

            Task<int> AuditCountAsync(Guid workspaceId, string action) => db.AuditLogs.IgnoreQueryFilters()
                .CountAsync(entry => entry.WorkspaceId == workspaceId && entry.Action == action, cancellationToken);
        }
        finally
        {
            await db.Database.EnsureDeletedAsync(CancellationToken.None);
        }
    }

    private static Workspace Workspace(string suffix) => new()
    {
        Name = "Reconciliation " + suffix,
        Slug = "reconciliation-" + suffix + '-' + Guid.NewGuid().ToString("N")
    };

    private static WorkspaceSubscription Subscription(
        Guid workspaceId,
        SubscriptionPlan plan,
        PlanPrice price,
        DateTimeOffset periodEnd) => new()
        {
            WorkspaceId = workspaceId,
            SubscriptionPlanId = plan.Id,
            PlanPriceId = price.Id,
            State = SubscriptionState.Active,
            PeriodStart = periodEnd.AddMonths(-1),
            PeriodEnd = periodEnd
        };
}
