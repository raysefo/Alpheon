namespace Alpheon.Domain;

public interface IWorkspaceEntity { Guid WorkspaceId { get; set; } }

public abstract class Entity
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? UpdatedAt { get; set; }
}

public enum WorkspaceRole { Owner, Admin, Analyst, Viewer }
public enum BillingInterval { Monthly, Yearly }
public enum SubscriptionState { Trial, Active, PastDue, CancelAtPeriodEnd, Cancelled, Expired }
public enum PaymentState { Pending, Processing, Succeeded, Failed, Refunded }
public enum EngineState { Provisioning, Stopped, Starting, Healthy, Degraded, Offline }

[Flags]
public enum PlanFeature
{
    None = 0, PaperTrading = 1, StrategyLab = 2, ExtendedHistory = 4,
    Telegram = 8, Team = 16, PriorityReports = 32
}

public sealed class Workspace : Entity
{
    public required string Name { get; set; }
    public required string Slug { get; set; }
    public string TimeZoneId { get; set; } = "Europe/Istanbul";
    public string? BillingEmail { get; set; }
    public bool IsActive { get; set; } = true;
    public ICollection<WorkspaceMembership> Memberships { get; set; } = [];
}

public sealed class WorkspaceMembership : Entity, IWorkspaceEntity
{
    public Guid WorkspaceId { get; set; }
    public required string UserId { get; set; }
    public WorkspaceRole Role { get; set; }
    public bool IsActive { get; set; } = true;
    public Workspace? Workspace { get; set; }
}

public sealed class WorkspaceInvitation : Entity, IWorkspaceEntity
{
    public Guid WorkspaceId { get; set; }
    public required string Email { get; set; }
    public WorkspaceRole Role { get; set; }
    public required string TokenHash { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? AcceptedAt { get; set; }
}

public sealed class SubscriptionPlan : Entity
{
    public required string Code { get; set; }
    public required string Name { get; set; }
    public required string Description { get; set; }
    public PlanFeature Features { get; set; }
    public int MaxWorkers { get; set; }
    public int MaxTeamMembers { get; set; }
    public int MaxUniverseSize { get; set; }
    public int ReportRetentionDays { get; set; }
    public bool IsActive { get; set; } = true;
    public int DisplayOrder { get; set; }
    public ICollection<PlanPrice> Prices { get; set; } = [];
}

public sealed class PlanPrice : Entity
{
    public Guid SubscriptionPlanId { get; set; }
    public BillingInterval Interval { get; set; }
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "TRY";
    public int TrialDays { get; set; } = 14;
    public string? ProviderProductReference { get; set; }
    public string? ProviderPlanReference { get; set; }
    public SubscriptionPlan? SubscriptionPlan { get; set; }
}

public sealed class WorkspaceSubscription : Entity, IWorkspaceEntity
{
    public Guid WorkspaceId { get; set; }
    public Guid SubscriptionPlanId { get; set; }
    public Guid? PlanPriceId { get; set; }
    public SubscriptionState State { get; set; }
    public DateTimeOffset PeriodStart { get; set; }
    public DateTimeOffset PeriodEnd { get; set; }
    public DateTimeOffset? TrialEndsAt { get; set; }
    public DateTimeOffset? GraceEndsAt { get; set; }
    public Guid? PendingPlanPriceId { get; set; }
    public string? ProviderSubscriptionReference { get; set; }
    public SubscriptionPlan? Plan { get; set; }
    public PlanPrice? Price { get; set; }
}

public sealed class PaymentTransaction : Entity, IWorkspaceEntity
{
    public Guid WorkspaceId { get; set; }
    public Guid PlanPriceId { get; set; }
    public PaymentState State { get; set; }
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "TRY";
    public required string IdempotencyKey { get; set; }
    public string? ProviderToken { get; set; }
    public string? ProviderPaymentReference { get; set; }
    public string? ProviderSubscriptionReference { get; set; }
    public string? CheckoutFormContent { get; set; }
    public string? ErrorCode { get; set; }
    public string? ErrorMessage { get; set; }
    public DateTimeOffset? PaidAt { get; set; }
}

public sealed class PaymentProviderEvent : Entity
{
    public required string EventKey { get; set; }
    public required string EventType { get; set; }
    public required string PayloadHash { get; set; }
    public DateTimeOffset ReceivedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ProcessedAt { get; set; }
}

public sealed class UsageCounter : Entity, IWorkspaceEntity
{
    public Guid WorkspaceId { get; set; }
    public required string Metric { get; set; }
    public long Value { get; set; }
    public DateTimeOffset PeriodStart { get; set; }
    public DateTimeOffset PeriodEnd { get; set; }
}

public sealed class EngineInstance : Entity, IWorkspaceEntity
{
    public Guid WorkspaceId { get; set; }
    public EngineState State { get; set; } = EngineState.Provisioning;
    public required string BaseUrl { get; set; }
    public required string DatabasePath { get; set; }
    public string? ProcessId { get; set; }
    public DateTimeOffset? LastHeartbeatAt { get; set; }
    public string? Version { get; set; }
}

public sealed class AuditLog : Entity, IWorkspaceEntity
{
    public Guid WorkspaceId { get; set; }
    public string? UserId { get; set; }
    public required string Action { get; set; }
    public required string Subject { get; set; }
    public string? DetailJson { get; set; }
}
