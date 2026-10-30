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
    Task<IReadOnlyList<EquityPointDto>> GetEquityAsync(int limit = 500, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CandleDto>> GetCandlesAsync(string symbol, int limit = 200, CancellationToken cancellationToken = default);
    Task<PerformanceDto?> GetPerformanceAsync(CancellationToken cancellationToken = default);
    Task<StrategyComparisonDto?> GetStrategyComparisonAsync(CancellationToken cancellationToken = default);
    Task<ReadinessDto?> GetReadinessAsync(CancellationToken cancellationToken = default);
    Task<EngineSettingsDto?> GetSettingsAsync(CancellationToken cancellationToken = default);
    Task<EngineCommandResultDto> SetRiskPerTradeAsync(decimal riskPerTrade, CancellationToken cancellationToken = default);
    Task<EngineCommandResultDto> TestTelegramAsync(CancellationToken cancellationToken = default);
    Task<EngineCommandResultDto> SendCommandAsync(string command, CancellationToken cancellationToken = default);
}

public sealed record CheckoutStartResult(bool Ready, string Message, string? Token, string? CheckoutUrl, string? CheckoutFormContent = null);
public sealed record PaymentCompletionResult(bool Succeeded, string Message, string? ProviderSubscriptionReference = null,
    string? ProviderPlanReference = null, DateTimeOffset? PeriodStart = null, DateTimeOffset? PeriodEnd = null,
    DateTimeOffset? TrialEndsAt = null, decimal? PaidAmount = null, string? Currency = null);
public sealed record PlanChangeResult(bool Succeeded, string Message, string? ProviderSubscriptionReference = null);
public sealed record ProviderSubscriptionOrder(string SubscriptionReference, string PlanReference, string OrderReference,
    string Status, DateTimeOffset PeriodStart, DateTimeOffset PeriodEnd, decimal Amount, string Currency);
public sealed record BillingCustomer(string Name, string Surname, string Email,
    string? GsmNumber = null, string? IdentityNumber = null, string? Address = null,
    string? City = null, string? Country = null);

public interface IPaymentGateway
{
    bool IsConfigured { get; }
    Task<CheckoutStartResult> StartSubscriptionAsync(Workspace workspace, PlanPrice price, BillingCustomer customer, string callbackUrl, CancellationToken cancellationToken = default);
    Task<PaymentCompletionResult> VerifyCheckoutAsync(string token, CancellationToken cancellationToken = default);
    Task<PlanChangeResult> ScheduleNextPeriodPlanChangeAsync(string providerSubscriptionReference, string providerPlanReference, CancellationToken cancellationToken = default);
    bool VerifyWebhookSignature(string payload, string signature);
    Task<PlanChangeResult> CancelSubscriptionAsync(string providerSubscriptionReference, CancellationToken cancellationToken = default) =>
        Task.FromResult(new PlanChangeResult(false, "Abonelik iptali bu sağlayıcıda desteklenmiyor."));
    Task<string?> GetSubscriptionStatusAsync(string providerSubscriptionReference, CancellationToken cancellationToken = default) =>
        Task.FromResult<string?>(null);
    Task<ProviderSubscriptionOrder?> GetSubscriptionOrderAsync(string providerSubscriptionReference, string orderReference,
        CancellationToken cancellationToken = default) => Task.FromResult<ProviderSubscriptionOrder?>(null);
}

public interface ISubscriptionService
{
    Task<CheckoutStartResult> StartCheckoutAsync(Guid workspaceId, string userId, Guid planPriceId, string callbackUrl, CancellationToken cancellationToken = default);
    Task<PaymentCompletionResult> CompleteCheckoutAsync(string token, CancellationToken cancellationToken = default);
    Task<string> GetCheckoutStatusAsync(Guid workspaceId, string userId, string token, CancellationToken cancellationToken = default);
    Task<PlanChangeResult> SchedulePlanChangeAsync(Guid workspaceId, string userId, Guid planPriceId, CancellationToken cancellationToken = default);
    Task<PlanChangeResult> StopRenewalAsync(Guid workspaceId, string userId, Guid? nextPlanPriceId = null,
        CancellationToken cancellationToken = default) => Task.FromResult(new PlanChangeResult(false, "Yenileme durdurulamadı."));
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
    Task<IReadOnlyList<WorkspaceSummary>> ListAsync(string userId, CancellationToken cancellationToken = default);
    Task SelectAsync(string userId, Guid workspaceId, CancellationToken cancellationToken = default);
}

public sealed record BillingPlanOption(
    Guid PriceId,
    string PlanCode,
    string PlanName,
    string Description,
    BillingInterval Interval,
    decimal Amount,
    string Currency,
    int TrialDays,
    PlanFeature Features,
    int MaxWorkers,
    int MaxTeamMembers,
    int MaxUniverseSize,
    int ReportRetentionDays,
    int ArtifactRetentionDays);
public sealed record BillingHistoryItem(DateTimeOffset CreatedAt, string PlanName, decimal Amount, string Currency, PaymentState State, string? ErrorMessage);
public sealed record BillingOverview(
    Guid WorkspaceId,
    string CurrentPlanCode,
    string CurrentPlanName,
    Guid? CurrentPriceId,
    decimal CurrentAmount,
    SubscriptionState State,
    DateTimeOffset? PeriodEnd,
    Guid? PendingPlanPriceId,
    string? PendingPlanName,
    bool PendingPlanProviderConfirmed,
    IReadOnlyList<BillingPlanOption> Options,
    IReadOnlyList<BillingHistoryItem> History,
    bool RenewalStopped = false,
    bool CancellationPending = false);
public interface IBillingPortalService { Task<BillingOverview> GetAsync(Guid workspaceId, string userId, CancellationToken cancellationToken = default); }

public static class NotificationPreferenceKeys
{
    public const string NewSignal = "new_signal";
    public const string BotStopped = "bot_stopped";
    public const string DataConnectionIssue = "data_connection_issue";
    public const string PositionLifecycle = "position_lifecycle";
    public const string RiskStop = "risk_stop";
    public const string DailySummary = "daily_summary";
    public const string WeeklySummary = "weekly_summary";
    public const string ApiTokenExpiry = "api_token_expiry";
    public const string PriceAlert = "price_alert";

    public static IReadOnlyDictionary<string, bool> Defaults { get; } = new Dictionary<string, bool>(StringComparer.Ordinal)
    {
        [NewSignal] = true,
        [BotStopped] = true,
        [DataConnectionIssue] = true,
        [PositionLifecycle] = true,
        [RiskStop] = true,
        [DailySummary] = false,
        [WeeklySummary] = true,
        [ApiTokenExpiry] = true,
        [PriceAlert] = true
    };
}

public sealed record NotificationPreferenceState(
    string Key,
    bool Enabled,
    NotificationDeliveryMode DeliveryMode,
    TimeOnly? QuietHoursStart,
    TimeOnly? QuietHoursEnd,
    string TimeZoneId);
public interface INotificationPreferenceService
{
    Task<IReadOnlyList<NotificationPreferenceState>> GetAsync(Guid workspaceId, string userId, CancellationToken cancellationToken = default);
    Task SetAsync(Guid workspaceId, string userId, string key, bool enabled, CancellationToken cancellationToken = default);
    Task SetScheduleAsync(Guid workspaceId, string userId, NotificationDeliveryMode deliveryMode, TimeOnly? quietHoursStart, TimeOnly? quietHoursEnd, string timeZoneId, CancellationToken cancellationToken = default);
}

public sealed class CurrentWorkspace : ICurrentWorkspace { public Guid? WorkspaceId { get; set; } }
