using Alpheon.Contracts;
using Alpheon.Domain;

namespace Alpheon.Application;

public interface ICurrentWorkspace { Guid? WorkspaceId { get; set; } }

public interface IEngineClient
{
    Task<BotHealthDto?> GetStatusAsync(CancellationToken cancellationToken = default);
    Task<UniverseSnapshotDto?> GetUniverseAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SignalEvaluationDto>> GetSignalsAsync(int limit = 100, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PositionDto>> GetPositionsAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TradeDto>> GetTradesAsync(int limit = 100, CancellationToken cancellationToken = default);
    Task<PerformanceDto?> GetPerformanceAsync(CancellationToken cancellationToken = default);
    Task<StrategyComparisonDto?> GetStrategyComparisonAsync(CancellationToken cancellationToken = default);
    Task<ReadinessDto?> GetReadinessAsync(CancellationToken cancellationToken = default);
    Task<EngineCommandResultDto> SendCommandAsync(string command, CancellationToken cancellationToken = default);
}

public sealed record CheckoutStartResult(bool Ready, string Message, string? Token, string? CheckoutUrl, string? CheckoutFormContent = null);
public sealed record PaymentCompletionResult(bool Succeeded, string Message, string? ProviderSubscriptionReference = null);
public sealed record BillingCustomer(string Name, string Surname, string Email);

public interface IPaymentGateway
{
    bool IsConfigured { get; }
    Task<CheckoutStartResult> StartSubscriptionAsync(Workspace workspace, PlanPrice price, BillingCustomer customer, string callbackUrl, CancellationToken cancellationToken = default);
    Task<PaymentCompletionResult> VerifyCheckoutAsync(string token, CancellationToken cancellationToken = default);
    bool VerifyWebhookSignature(string payload, string signature);
}

public interface ISubscriptionService
{
    Task<CheckoutStartResult> StartCheckoutAsync(Guid workspaceId, Guid planPriceId, string callbackUrl, CancellationToken cancellationToken = default);
    Task<PaymentCompletionResult> CompleteCheckoutAsync(string token, CancellationToken cancellationToken = default);
    Task<string> GetCheckoutStatusAsync(Guid workspaceId, string token, CancellationToken cancellationToken = default);
    Task SchedulePlanChangeAsync(Guid workspaceId, Guid planPriceId, CancellationToken cancellationToken = default);
}

public interface IEntitlementService
{
    Task<bool> HasFeatureAsync(Guid workspaceId, PlanFeature feature, CancellationToken cancellationToken = default);
    Task RequireFeatureAsync(Guid workspaceId, PlanFeature feature, CancellationToken cancellationToken = default);
}

public interface IUsageMeter
{
    Task<long> GetUsageAsync(Guid workspaceId, string metric, DateTimeOffset periodStart, CancellationToken cancellationToken = default);
    Task IncrementAsync(Guid workspaceId, string metric, long amount = 1, CancellationToken cancellationToken = default);
}

public interface IPaymentReconciliationService { Task ReconcileAsync(CancellationToken cancellationToken = default); }
public interface IPaymentWebhookProcessor
{
    Task<bool> ProcessAsync(string payload, string signature, CancellationToken cancellationToken = default);
}

public sealed record WorkspaceSummary(Guid Id, string Name, string Slug, WorkspaceRole Role);
public interface IWorkspaceService
{
    Task<WorkspaceSummary> ProvisionForUserAsync(string userId, string email, string? preferredName = null, CancellationToken cancellationToken = default);
    Task<WorkspaceSummary?> GetPrimaryAsync(string userId, CancellationToken cancellationToken = default);
}

public sealed record BillingPlanOption(Guid PriceId, string PlanCode, string PlanName, string Description, BillingInterval Interval, decimal Amount, string Currency, int TrialDays, int MaxTeamMembers, int ReportRetentionDays);
public sealed record BillingHistoryItem(DateTimeOffset CreatedAt, string PlanName, decimal Amount, string Currency, PaymentState State, string? ErrorMessage);
public sealed record BillingOverview(Guid WorkspaceId, string CurrentPlanCode, string CurrentPlanName, Guid? CurrentPriceId, decimal CurrentAmount, SubscriptionState State, DateTimeOffset? PeriodEnd, IReadOnlyList<BillingPlanOption> Options, IReadOnlyList<BillingHistoryItem> History);
public interface IBillingPortalService { Task<BillingOverview> GetAsync(Guid workspaceId, CancellationToken cancellationToken = default); }

public sealed class CurrentWorkspace : ICurrentWorkspace { public Guid? WorkspaceId { get; set; } }
