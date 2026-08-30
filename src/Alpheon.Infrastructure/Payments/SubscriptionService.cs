using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Alpheon.Infrastructure.Payments;

public sealed class SubscriptionService(
    IDbContextFactory<ApplicationDbContext> dbFactory,
    IPaymentGateway gateway,
    IOptions<IyzicoOptions> options,
    ILogger<SubscriptionService> logger) : ISubscriptionService
{
    private static readonly SubscriptionState[] EntitledStates = [SubscriptionState.Trial, SubscriptionState.Active, SubscriptionState.PastDue, SubscriptionState.CancelAtPeriodEnd];
    private readonly IyzicoOptions _options = options.Value;

    public async Task<CheckoutStartResult> StartCheckoutAsync(Guid workspaceId, Guid planPriceId, string callbackUrl, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var workspace = await db.Workspaces.AsNoTracking().SingleOrDefaultAsync(x => x.Id == workspaceId && x.IsActive, cancellationToken);
        var price = await db.PlanPrices.IgnoreQueryFilters().Include(x => x.SubscriptionPlan)
            .SingleOrDefaultAsync(x => x.Id == planPriceId && x.SubscriptionPlan!.IsActive, cancellationToken);
        if (workspace is null || price is null) return new(false, "Çalışma alanı veya abonelik planı bulunamadı.", null, null);

        var now = DateTimeOffset.UtcNow;
        var samePlanActive = await db.WorkspaceSubscriptions.IgnoreQueryFilters().AnyAsync(x =>
            x.WorkspaceId == workspaceId && x.PlanPriceId == price.Id && EntitledStates.Contains(x.State) && x.PeriodEnd > now, cancellationToken);
        if (samePlanActive) return new(false, "Bu plan ve faturalama dönemi zaten aktif.", null, null);

        var owner = await (from membership in db.WorkspaceMemberships.IgnoreQueryFilters()
                           join user in db.Users on membership.UserId equals user.Id
                           where membership.WorkspaceId == workspaceId && membership.Role == WorkspaceRole.Owner && membership.IsActive
                           select user).AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        var customer = new BillingCustomer(
            string.IsNullOrWhiteSpace(owner?.FirstName) ? workspace.Name : owner.FirstName,
            string.IsNullOrWhiteSpace(owner?.LastName) ? "Yetkili" : owner.LastName,
            owner?.Email ?? workspace.BillingEmail ?? "uye@alpheon.local");

        if (!gateway.IsConfigured && _options.SandboxAutoActivate)
        {
            var transaction = NewTransaction(workspaceId, price, "sandbox-" + Guid.NewGuid().ToString("N"));
            transaction.State = PaymentState.Succeeded;
            transaction.PaidAt = now;
            db.PaymentTransactions.Add(transaction);
            await ActivateAsync(db, workspaceId, price, "sandbox", cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            return new(true, "Geliştirme sandbox aboneliği etkinleştirildi.", transaction.ProviderToken, null);
        }

        var result = await gateway.StartSubscriptionAsync(workspace, price, customer, callbackUrl, cancellationToken);
        if (!result.Ready || string.IsNullOrWhiteSpace(result.Token)) return result;

        var pending = NewTransaction(workspaceId, price, result.Token);
        pending.CheckoutFormContent = result.CheckoutFormContent;
        db.PaymentTransactions.Add(pending);
        await db.SaveChangesAsync(cancellationToken);
        var checkoutUrl = result.CheckoutUrl ?? $"/api/payments/iyzico/form/{Uri.EscapeDataString(result.Token)}";
        return result with { CheckoutUrl = checkoutUrl, CheckoutFormContent = null };
    }

    public async Task<PaymentCompletionResult> CompleteCheckoutAsync(string token, CancellationToken cancellationToken = default)
    {
        if (!SafeToken(token)) return new(false, "Ödeme token bilgisi geçersiz.");
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var transaction = await db.PaymentTransactions.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.ProviderToken == token, cancellationToken);
        if (transaction is null) return new(false, "Ödeme işlemi bulunamadı.");
        if (transaction.State == PaymentState.Succeeded) return new(true, "Ödeme daha önce doğrulandı.", transaction.ProviderSubscriptionReference);
        if (transaction.State == PaymentState.Failed) return new(false, "Ödeme daha önce başarısız olarak doğrulandı.");

        transaction.State = PaymentState.Processing;
        await db.SaveChangesAsync(cancellationToken);
        var result = await gateway.VerifyCheckoutAsync(token, cancellationToken);
        if (!result.Succeeded)
        {
            transaction.State = PaymentState.Pending;
            transaction.ErrorMessage = result.Message;
            await db.SaveChangesAsync(cancellationToken);
            return result;
        }

        var price = await db.PlanPrices.IgnoreQueryFilters().Include(x => x.SubscriptionPlan).SingleAsync(x => x.Id == transaction.PlanPriceId, cancellationToken);
        transaction.State = PaymentState.Succeeded;
        transaction.PaidAt = DateTimeOffset.UtcNow;
        transaction.ProviderSubscriptionReference = result.ProviderSubscriptionReference;
        transaction.CheckoutFormContent = null;
        transaction.ErrorCode = null;
        transaction.ErrorMessage = null;
        await ActivateAsync(db, transaction.WorkspaceId, price, result.ProviderSubscriptionReference, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Abonelik etkinleştirildi: {WorkspaceId} {PlanCode}", transaction.WorkspaceId, price.SubscriptionPlan!.Code);
        return result;
    }

    public async Task<string> GetCheckoutStatusAsync(Guid workspaceId, string token, CancellationToken cancellationToken = default)
    {
        if (!SafeToken(token)) return "unknown";
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var state = await db.PaymentTransactions.IgnoreQueryFilters()
            .Where(x => x.WorkspaceId == workspaceId && x.ProviderToken == token)
            .Select(x => (PaymentState?)x.State).SingleOrDefaultAsync(cancellationToken);
        if (state is null) return "unknown";
        if (state == PaymentState.Succeeded) return "success";
        if (state == PaymentState.Failed) return "failed";
        await CompleteCheckoutAsync(token, cancellationToken);
        return await db.PaymentTransactions.IgnoreQueryFilters().Where(x => x.WorkspaceId == workspaceId && x.ProviderToken == token)
            .Select(x => x.State == PaymentState.Succeeded ? "success" : x.State == PaymentState.Failed ? "failed" : "pending")
            .SingleAsync(cancellationToken);
    }

    public async Task SchedulePlanChangeAsync(Guid workspaceId, Guid planPriceId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var target = await db.PlanPrices.IgnoreQueryFilters().Include(x => x.SubscriptionPlan).SingleOrDefaultAsync(x => x.Id == planPriceId && x.SubscriptionPlan!.IsActive, cancellationToken)
            ?? throw new InvalidOperationException("Hedef plan bulunamadı.");
        var current = await db.WorkspaceSubscriptions.IgnoreQueryFilters().OrderByDescending(x => x.PeriodEnd)
            .FirstOrDefaultAsync(x => x.WorkspaceId == workspaceId && EntitledStates.Contains(x.State), cancellationToken)
            ?? throw new InvalidOperationException("Aktif abonelik bulunamadı.");
        if (current.PlanPriceId == planPriceId) throw new InvalidOperationException("Bu plan zaten aktif.");
        current.PendingPlanPriceId = target.Id;
        current.State = SubscriptionState.CancelAtPeriodEnd;
        current.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
    }

    private static PaymentTransaction NewTransaction(Guid workspaceId, PlanPrice price, string token) => new()
    {
        WorkspaceId = workspaceId,
        PlanPriceId = price.Id,
        Amount = price.Amount,
        Currency = price.Currency,
        ProviderToken = token,
        IdempotencyKey = $"{workspaceId:N}:{price.Id:N}:{Guid.NewGuid():N}",
        State = PaymentState.Pending
    };

    private static async Task ActivateAsync(ApplicationDbContext db, Guid workspaceId, PlanPrice price, string? providerReference, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var existing = await db.WorkspaceSubscriptions.IgnoreQueryFilters()
            .Where(x => x.WorkspaceId == workspaceId && EntitledStates.Contains(x.State)).ToListAsync(cancellationToken);
        foreach (var item in existing) { item.State = SubscriptionState.Cancelled; item.PeriodEnd = now; item.UpdatedAt = now; }
        db.WorkspaceSubscriptions.Add(new WorkspaceSubscription
        {
            WorkspaceId = workspaceId,
            SubscriptionPlanId = price.SubscriptionPlanId,
            PlanPriceId = price.Id,
            State = price.TrialDays > 0 ? SubscriptionState.Trial : SubscriptionState.Active,
            PeriodStart = now,
            PeriodEnd = price.Interval == BillingInterval.Yearly ? now.AddYears(1) : now.AddMonths(1),
            TrialEndsAt = price.TrialDays > 0 ? now.AddDays(price.TrialDays) : null,
            ProviderSubscriptionReference = providerReference
        });
    }

    private static bool SafeToken(string token) => token.Length is > 0 and <= 256 && token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');
}
