using Alpheon.Application;
using Alpheon.Domain;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Alpheon.Infrastructure.Persistence;

public sealed class ApplicationDbContext(
    DbContextOptions<ApplicationDbContext> options,
    ICurrentWorkspace currentWorkspace) : IdentityDbContext<ApplicationUser>(options)
{
    public DbSet<Workspace> Workspaces => Set<Workspace>();
    public DbSet<WorkspaceMembership> WorkspaceMemberships => Set<WorkspaceMembership>();
    public DbSet<WorkspaceInvitation> WorkspaceInvitations => Set<WorkspaceInvitation>();
    public DbSet<SubscriptionPlan> SubscriptionPlans => Set<SubscriptionPlan>();
    public DbSet<PlanPrice> PlanPrices => Set<PlanPrice>();
    public DbSet<WorkspaceSubscription> WorkspaceSubscriptions => Set<WorkspaceSubscription>();
    public DbSet<PaymentTransaction> PaymentTransactions => Set<PaymentTransaction>();
    public DbSet<PaymentProviderEvent> PaymentProviderEvents => Set<PaymentProviderEvent>();
    public DbSet<UsageCounter> UsageCounters => Set<UsageCounter>();
    public DbSet<EngineInstance> EngineInstances => Set<EngineInstance>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<Workspace>(b =>
        {
            b.HasIndex(x => x.Slug).IsUnique();
            b.Property(x => x.Name).HasMaxLength(160);
            b.Property(x => x.Slug).HasMaxLength(96);
        });
        builder.Entity<WorkspaceMembership>(b =>
        {
            b.HasIndex(x => new { x.WorkspaceId, x.UserId }).IsUnique();
            b.HasOne(x => x.Workspace).WithMany(x => x.Memberships).HasForeignKey(x => x.WorkspaceId);
            ApplyWorkspaceFilter(b);
        });
        builder.Entity<WorkspaceInvitation>(b =>
        {
            b.HasIndex(x => x.TokenHash).IsUnique();
            ApplyWorkspaceFilter(b);
        });
        builder.Entity<SubscriptionPlan>(b =>
        {
            b.HasIndex(x => x.Code).IsUnique();
            b.Property(x => x.Code).HasMaxLength(32);
            b.Property(x => x.Name).HasMaxLength(96);
        });
        builder.Entity<PlanPrice>(b =>
        {
            b.HasIndex(x => new { x.SubscriptionPlanId, x.Interval }).IsUnique();
            b.Property(x => x.Amount).HasPrecision(18, 2);
            b.HasOne(x => x.SubscriptionPlan).WithMany(x => x.Prices).HasForeignKey(x => x.SubscriptionPlanId);
        });
        builder.Entity<WorkspaceSubscription>(b =>
        {
            b.HasIndex(x => new { x.WorkspaceId, x.State });
            b.HasOne(x => x.Plan).WithMany().HasForeignKey(x => x.SubscriptionPlanId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(x => x.Price).WithMany().HasForeignKey(x => x.PlanPriceId).OnDelete(DeleteBehavior.Restrict);
            ApplyWorkspaceFilter(b);
        });
        builder.Entity<PaymentTransaction>(b =>
        {
            b.HasIndex(x => x.IdempotencyKey).IsUnique();
            b.HasIndex(x => x.ProviderToken).IsUnique().HasFilter("[ProviderToken] IS NOT NULL");
            b.Property(x => x.Amount).HasPrecision(18, 2);
            ApplyWorkspaceFilter(b);
        });
        builder.Entity<PaymentProviderEvent>(b => b.HasIndex(x => x.EventKey).IsUnique());
        builder.Entity<UsageCounter>(b =>
        {
            b.HasIndex(x => new { x.WorkspaceId, x.Metric, x.PeriodStart }).IsUnique();
            ApplyWorkspaceFilter(b);
        });
        builder.Entity<EngineInstance>(b =>
        {
            b.HasIndex(x => x.WorkspaceId).IsUnique();
            ApplyWorkspaceFilter(b);
        });
        builder.Entity<AuditLog>(ApplyWorkspaceFilter);

        SeedPlans(builder);
    }

    private void ApplyWorkspaceFilter<TEntity>(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<TEntity> builder)
        where TEntity : class, IWorkspaceEntity =>
        builder.HasQueryFilter(x => currentWorkspace.WorkspaceId.HasValue && x.WorkspaceId == currentWorkspace.WorkspaceId.Value);

    private static void SeedPlans(ModelBuilder builder)
    {
        var paperId = Guid.Parse("10000000-0000-0000-0000-000000000001");
        var analysisId = Guid.Parse("10000000-0000-0000-0000-000000000002");
        var proId = Guid.Parse("10000000-0000-0000-0000-000000000003");
        var seededAt = new DateTimeOffset(2026, 8, 30, 0, 0, 0, TimeSpan.Zero);
        builder.Entity<SubscriptionPlan>().HasData(
            new SubscriptionPlan { Id = paperId, CreatedAt = seededAt, Code = "PAPER", Name = "Paper", Description = "Risk almadan temel paper-trading deneyimi.", Features = PlanFeature.PaperTrading, MaxWorkers = 1, MaxTeamMembers = 1, MaxUniverseSize = 5, ReportRetentionDays = 30, DisplayOrder = 1 },
            new SubscriptionPlan { Id = analysisId, CreatedAt = seededAt, Code = "ANALYSIS", Name = "Analiz", Description = "Strateji laboratuvarı ve genişletilmiş veri görünürlüğü.", Features = PlanFeature.PaperTrading | PlanFeature.StrategyLab | PlanFeature.ExtendedHistory | PlanFeature.Telegram, MaxWorkers = 1, MaxTeamMembers = 3, MaxUniverseSize = 20, ReportRetentionDays = 365, DisplayOrder = 2 },
            new SubscriptionPlan { Id = proId, CreatedAt = seededAt, Code = "PRO", Name = "Profesyonel", Description = "Ekipler için tam analiz, raporlama ve öncelikli çalışma alanı.", Features = PlanFeature.PaperTrading | PlanFeature.StrategyLab | PlanFeature.ExtendedHistory | PlanFeature.Telegram | PlanFeature.Team | PlanFeature.PriorityReports, MaxWorkers = 2, MaxTeamMembers = 10, MaxUniverseSize = 20, ReportRetentionDays = 1095, DisplayOrder = 3 });
        builder.Entity<PlanPrice>().HasData(
            Price("20000000-0000-0000-0000-000000000001", analysisId, BillingInterval.Monthly, 690m, seededAt),
            Price("20000000-0000-0000-0000-000000000002", analysisId, BillingInterval.Yearly, 6900m, seededAt),
            Price("20000000-0000-0000-0000-000000000003", proId, BillingInterval.Monthly, 1490m, seededAt),
            Price("20000000-0000-0000-0000-000000000004", proId, BillingInterval.Yearly, 14900m, seededAt));
    }

    private static PlanPrice Price(string id, Guid planId, BillingInterval interval, decimal amount, DateTimeOffset createdAt) =>
        new() { Id = Guid.Parse(id), CreatedAt = createdAt, SubscriptionPlanId = planId, Interval = interval, Amount = amount, Currency = "TRY", TrialDays = 14 };
}
