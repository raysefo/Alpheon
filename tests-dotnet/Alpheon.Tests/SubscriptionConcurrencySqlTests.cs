using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Payments;
using Alpheon.Infrastructure.Persistence;
using Alpheon.Infrastructure.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Alpheon.Tests;

public sealed class SubscriptionConcurrencySqlTests
{
    [LocalSqlFact]
    public async Task ConcurrentCallbacks_AreIdempotent_AndLeaveOneEffectiveSubscription()
    {
        var databaseName = "AlpheonSubscriptionTest_" + Guid.NewGuid().ToString("N");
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
            var paper = await db.SubscriptionPlans.SingleAsync(plan => plan.Code == "PAPER", cancellationToken);
            var targetPrice = await db.PlanPrices.Include(price => price.SubscriptionPlan)
                .Where(price => price.SubscriptionPlan!.Code != "PAPER")
                .OrderBy(price => price.SubscriptionPlan!.DisplayOrder)
                .ThenBy(price => price.Interval)
                .FirstAsync(cancellationToken);
            var workspace = new Workspace { Name = "Subscription concurrency", Slug = "subscription-concurrency" };
            var now = DateTimeOffset.UtcNow;
            db.Workspaces.Add(workspace);
            db.Users.AddRange(
                new ApplicationUser { Id = "owner", UserName = "owner" },
                new ApplicationUser { Id = "viewer", UserName = "viewer" });
            db.WorkspaceMemberships.AddRange(
                new WorkspaceMembership { WorkspaceId = workspace.Id, UserId = "owner", Role = WorkspaceRole.Owner },
                new WorkspaceMembership { WorkspaceId = workspace.Id, UserId = "viewer", Role = WorkspaceRole.Viewer });
            db.WorkspaceSubscriptions.Add(new WorkspaceSubscription
            {
                WorkspaceId = workspace.Id,
                Plan = paper,
                SubscriptionPlanId = paper.Id,
                State = SubscriptionState.Active,
                PeriodStart = now.AddDays(-1),
                PeriodEnd = DateTimeOffset.MaxValue
            });
            var duplicatePayment = Payment(workspace.Id, targetPrice.Id, "same-token", "same-idempotency");
            db.PaymentTransactions.Add(duplicatePayment);
            await db.SaveChangesAsync(cancellationToken);

            var duplicateGateway = new BarrierGateway(2);
            var duplicateService = Service(duplicateGateway);
            var duplicateResults = await Task.WhenAll(
                duplicateService.CompleteCheckoutAsync("same-token", cancellationToken),
                duplicateService.CompleteCheckoutAsync("same-token", cancellationToken));

            Assert.All(duplicateResults, result => Assert.True(result.Succeeded));
            Assert.Equal(2, duplicateGateway.VerifyCalls);
            Assert.Equal(1, await db.WorkspaceSubscriptions.IgnoreQueryFilters()
                .CountAsync(subscription => subscription.WorkspaceId == workspace.Id &&
                    subscription.PlanPriceId == targetPrice.Id, cancellationToken));
            Assert.Equal(1, await ActiveCountAsync());

            var lateFailure = new FixedGateway(new(false, "GecikmiÅŸ baÅŸarÄ±sÄ±z doÄŸrulama."));
            var terminalResult = await Service(lateFailure).CompleteCheckoutAsync("same-token", cancellationToken);
            Assert.True(terminalResult.Succeeded);
            Assert.Equal(0, lateFailure.VerifyCalls);
            Assert.Equal(PaymentState.Succeeded, await db.PaymentTransactions.IgnoreQueryFilters()
                .Where(payment => payment.Id == duplicatePayment.Id)
                .Select(payment => payment.State)
                .SingleAsync(cancellationToken));

            db.PaymentTransactions.AddRange(
                Payment(workspace.Id, targetPrice.Id, "token-a", "idempotency-a"),
                Payment(workspace.Id, targetPrice.Id, "token-b", "idempotency-b"));
            await db.SaveChangesAsync(cancellationToken);
            var workspaceGateway = new BarrierGateway(2);
            var workspaceService = Service(workspaceGateway);
            var workspaceResults = await Task.WhenAll(
                workspaceService.CompleteCheckoutAsync("token-a", cancellationToken),
                workspaceService.CompleteCheckoutAsync("token-b", cancellationToken));

            Assert.All(workspaceResults, result => Assert.True(result.Succeeded));
            Assert.Equal(1, await ActiveCountAsync());
            Assert.Equal(3, await db.WorkspaceSubscriptions.IgnoreQueryFilters()
                .CountAsync(subscription => subscription.WorkspaceId == workspace.Id &&
                    subscription.PlanPriceId == targetPrice.Id, cancellationToken));
            Assert.Equal(3, await db.PaymentTransactions.IgnoreQueryFilters()
                .CountAsync(payment => payment.WorkspaceId == workspace.Id && payment.State == PaymentState.Succeeded, cancellationToken));

            var activePlanGateway = new CheckoutGateway();
            var activePlanResult = await Service(activePlanGateway).StartCheckoutAsync(
                workspace.Id, "owner", targetPrice.Id, "https://localhost/callback", cancellationToken);
            Assert.False(activePlanResult.Ready);
            Assert.Contains("zaten aktif", activePlanResult.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(0, activePlanGateway.StartCalls);

            var checkoutPrice = await db.PlanPrices.Include(price => price.SubscriptionPlan)
                .Where(price => price.Id != targetPrice.Id && price.SubscriptionPlan!.Code != "PAPER" &&
                    price.Interval == targetPrice.Interval)
                .OrderBy(price => price.SubscriptionPlan!.DisplayOrder)
                .ThenBy(price => price.Interval)
                .FirstAsync(cancellationToken);
            var deniedGateway = new CheckoutGateway();
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Service(deniedGateway).StartCheckoutAsync(
                workspace.Id, "viewer", checkoutPrice.Id, "https://localhost/callback", cancellationToken));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Service(deniedGateway).SchedulePlanChangeAsync(
                workspace.Id, "viewer", checkoutPrice.Id, cancellationToken));
            Assert.Equal(0, deniedGateway.StartCalls);
            var billing = new BillingPortalService(factory);
            Assert.Empty((await billing.GetAsync(workspace.Id, "viewer", cancellationToken)).History);
            Assert.NotEmpty((await billing.GetAsync(workspace.Id, "owner", cancellationToken)).History);

            var activeSubscriptionId = await db.WorkspaceSubscriptions.IgnoreQueryFilters().Where(item => item.WorkspaceId == workspace.Id && item.State == SubscriptionState.Trial).Select(item => item.Id).SingleAsync(cancellationToken);
            await db.WorkspaceSubscriptions.IgnoreQueryFilters().Where(item => item.Id == activeSubscriptionId).ExecuteUpdateAsync(update => update.SetProperty(item => item.State, SubscriptionState.Expired).SetProperty(item => item.RenewalStoppedAt, DateTimeOffset.UtcNow).SetProperty(item => item.PeriodEnd, DateTimeOffset.UtcNow.AddSeconds(-1)), cancellationToken);
            var checkoutGateway = new CheckoutGateway();
            var checkoutService = Service(checkoutGateway);
            var firstCheckoutTask = checkoutService.StartCheckoutAsync(
                workspace.Id, "owner", checkoutPrice.Id, "https://localhost/callback", cancellationToken);
            await checkoutGateway.Entered.WaitAsync(cancellationToken);

            var overlappingCheckout = await checkoutService.StartCheckoutAsync(
                workspace.Id, "owner", checkoutPrice.Id, "https://localhost/callback", cancellationToken);
            Assert.False(overlappingCheckout.Ready);
            Assert.Contains("başlatılıyor", overlappingCheckout.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(1, checkoutGateway.StartCalls);

            checkoutGateway.Release();
            var firstCheckout = await firstCheckoutTask;
            Assert.True(firstCheckout.Ready);
            Assert.Equal("checkout-token", firstCheckout.Token);
            var resumedCheckout = await checkoutService.StartCheckoutAsync(
                workspace.Id, "owner", checkoutPrice.Id, "https://localhost/callback", cancellationToken);
            Assert.True(resumedCheckout.Ready);
            Assert.Equal(firstCheckout.Token, resumedCheckout.Token);
            Assert.Equal("/api/payments/iyzico/form/checkout-token", resumedCheckout.CheckoutUrl);
            Assert.Equal(1, checkoutGateway.StartCalls);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => checkoutService.GetCheckoutStatusAsync(
                workspace.Id, "viewer", "checkout-token", cancellationToken));
            Assert.Equal(1, await db.PaymentTransactions.IgnoreQueryFilters()
                .CountAsync(payment => payment.WorkspaceId == workspace.Id && payment.PlanPriceId == checkoutPrice.Id,
                    cancellationToken));
            var claimedPayment = await db.PaymentTransactions.IgnoreQueryFilters().AsNoTracking()
                .SingleAsync(payment => payment.WorkspaceId == workspace.Id && payment.PlanPriceId == checkoutPrice.Id,
                    cancellationToken);
            Assert.Equal("owner", claimedPayment.InitiatedByUserId);
            var checkoutAudit = await db.AuditLogs.IgnoreQueryFilters().AsNoTracking()
                .SingleAsync(entry => entry.WorkspaceId == workspace.Id && entry.Action == "billing.checkout.started" &&
                    entry.Subject == $"payment:{claimedPayment.Id:N}", cancellationToken);
            Assert.Equal("owner", checkoutAudit.UserId);
            Assert.DoesNotContain("checkout-token", checkoutAudit.DetailJson, StringComparison.Ordinal);
            Assert.DoesNotContain("<form>", checkoutAudit.DetailJson, StringComparison.Ordinal);

            var failurePrice = await db.PlanPrices.Include(price => price.SubscriptionPlan)
                .Where(price => price.Id != targetPrice.Id && price.Id != checkoutPrice.Id && price.SubscriptionPlan!.Code != "PAPER")
                .OrderBy(price => price.SubscriptionPlan!.DisplayOrder)
                .ThenBy(price => price.Interval)
                .FirstAsync(cancellationToken);
            await db.PaymentTransactions.IgnoreQueryFilters().Where(item => item.Id == claimedPayment.Id).ExecuteUpdateAsync(update => update.SetProperty(item => item.State, PaymentState.Failed), cancellationToken);
            var failedStart = await Service(new CheckoutFailureGateway()).StartCheckoutAsync(
                workspace.Id, "owner", failurePrice.Id, "https://localhost/callback", cancellationToken);
            Assert.False(failedStart.Ready);
            var failedPayment = await db.PaymentTransactions.IgnoreQueryFilters().AsNoTracking()
                .SingleAsync(payment => payment.WorkspaceId == workspace.Id && payment.PlanPriceId == failurePrice.Id,
                    cancellationToken);
            Assert.Equal(PaymentState.Failed, failedPayment.State);
            var failedAudit = await db.AuditLogs.IgnoreQueryFilters().AsNoTracking()
                .SingleAsync(entry => entry.Subject == $"payment:{failedPayment.Id:N}" && entry.Action == "billing.checkout.failed",
                    cancellationToken);
            Assert.Equal("owner", failedAudit.UserId);
            Assert.Equal("FAILED", failedAudit.ResultCode);

            await db.WorkspaceSubscriptions.IgnoreQueryFilters().Where(item => item.Id == activeSubscriptionId).ExecuteUpdateAsync(update => update.SetProperty(item => item.State, SubscriptionState.Active).SetProperty(item => item.RenewalStoppedAt, (DateTimeOffset?)null).SetProperty(item => item.PeriodEnd, DateTimeOffset.UtcNow.AddMonths(1)), cancellationToken);
            targetPrice.ProviderProductReference = "shared-product";
            checkoutPrice.ProviderProductReference = "shared-product";
            checkoutPrice.ProviderPlanReference = "target-plan";
            await db.SaveChangesAsync(cancellationToken);
            var planChange = await checkoutService.SchedulePlanChangeAsync(workspace.Id, "owner", checkoutPrice.Id, cancellationToken);
            Assert.True(planChange.Succeeded, planChange.Message);
            var planAudit = await db.AuditLogs.IgnoreQueryFilters().AsNoTracking()
                .SingleAsync(entry => entry.WorkspaceId == workspace.Id && entry.Action == "billing.plan-change.scheduled",
                    cancellationToken);
            Assert.Equal("owner", planAudit.UserId);
            Assert.DoesNotContain("checkout-token", planAudit.DetailJson, StringComparison.Ordinal);
            Assert.Equal(3, await db.AuditLogs.IgnoreQueryFilters()
                .CountAsync(entry => entry.WorkspaceId == workspace.Id && entry.Action == "billing.subscription.activated",
                    cancellationToken));

            SubscriptionService Service(IPaymentGateway gateway) => new(
                factory,
                gateway,
                Options.Create(new IyzicoOptions()),
                NullLogger<SubscriptionService>.Instance);

            Task<int> ActiveCountAsync()
            {
                var instant = DateTimeOffset.UtcNow;
                return db.WorkspaceSubscriptions.IgnoreQueryFilters()
                    .Where(SubscriptionEntitlementPolicy.ActiveAt(instant))
                    .CountAsync(subscription => subscription.WorkspaceId == workspace.Id, cancellationToken);
            }
        }
        finally
        {
            await db.Database.EnsureDeletedAsync(CancellationToken.None);
        }
    }

    private static PaymentTransaction Payment(Guid workspaceId, Guid planPriceId, string token, string idempotencyKey) => new()
    {
        WorkspaceId = workspaceId,
        PlanPriceId = planPriceId,
        State = PaymentState.Pending,
        Amount = 1,
        Currency = "TRY",
        ProviderToken = token,
        IdempotencyKey = idempotencyKey
    };

    private sealed class BarrierGateway(int expectedCalls) : IPaymentGateway
    {
        private readonly TaskCompletionSource _allEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _verifyCalls;

        public bool IsConfigured => true;
        public int VerifyCalls => Volatile.Read(ref _verifyCalls);

        public Task<CheckoutStartResult> StartSubscriptionAsync(Workspace workspace, PlanPrice price, BillingCustomer customer,
            string callbackUrl, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public async Task<PaymentCompletionResult> VerifyCheckoutAsync(string token, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _verifyCalls) == expectedCalls)
                _allEntered.TrySetResult();
            await _allEntered.Task.WaitAsync(cancellationToken);
            return new(true, "DoÄŸrulandÄ±.", "provider-" + token);
        }

        public bool VerifyWebhookSignature(string payload, string signature) => true;
        public Task<PlanChangeResult> ScheduleNextPeriodPlanChangeAsync(string providerSubscriptionReference,
            string providerPlanReference, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class FixedGateway(PaymentCompletionResult result) : IPaymentGateway
    {
        public bool IsConfigured => true;
        public int VerifyCalls { get; private set; }

        public Task<CheckoutStartResult> StartSubscriptionAsync(Workspace workspace, PlanPrice price, BillingCustomer customer,
            string callbackUrl, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<PaymentCompletionResult> VerifyCheckoutAsync(string token, CancellationToken cancellationToken = default)
        {
            VerifyCalls++;
            return Task.FromResult(result);
        }

        public bool VerifyWebhookSignature(string payload, string signature) => true;
        public Task<PlanChangeResult> ScheduleNextPeriodPlanChangeAsync(string providerSubscriptionReference,
            string providerPlanReference, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class CheckoutGateway : IPaymentGateway
    {
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _startCalls;

        public bool IsConfigured => true;
        public int StartCalls => Volatile.Read(ref _startCalls);
        public Task Entered => _entered.Task;

        public async Task<CheckoutStartResult> StartSubscriptionAsync(Workspace workspace, PlanPrice price, BillingCustomer customer,
            string callbackUrl, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _startCalls);
            _entered.TrySetResult();
            await _release.Task.WaitAsync(cancellationToken);
            return new(true, "Ã–deme formu hazÄ±r.", "checkout-token", null, "<form>fixture</form>");
        }

        public Task<PaymentCompletionResult> VerifyCheckoutAsync(string token, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public bool VerifyWebhookSignature(string payload, string signature) => true;
        public Task<PlanChangeResult> ScheduleNextPeriodPlanChangeAsync(string providerSubscriptionReference,
            string providerPlanReference, CancellationToken cancellationToken = default) =>
            Task.FromResult(new PlanChangeResult(true, "DÃ¶nem sonu deÄŸiÅŸikliÄŸi onaylandÄ±."));
        public void Release() => _release.TrySetResult();
    }

    private sealed class CheckoutFailureGateway : IPaymentGateway
    {
        public bool IsConfigured => true;

        public Task<CheckoutStartResult> StartSubscriptionAsync(Workspace workspace, PlanPrice price, BillingCustomer customer,
            string callbackUrl, CancellationToken cancellationToken = default) =>
            Task.FromResult(new CheckoutStartResult(false, "SaÄŸlayÄ±cÄ± Ã¶deme formunu hazÄ±rlayamadÄ±.", null, null));

        public Task<PaymentCompletionResult> VerifyCheckoutAsync(string token, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public bool VerifyWebhookSignature(string payload, string signature) => true;
        public Task<PlanChangeResult> ScheduleNextPeriodPlanChangeAsync(string providerSubscriptionReference,
            string providerPlanReference, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
