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
    public DbSet<MarketPreviewRequestWindow> MarketPreviewRequestWindows => Set<MarketPreviewRequestWindow>();
    public DbSet<MarketPreviewCacheEntry> MarketPreviewCacheEntries => Set<MarketPreviewCacheEntry>();
    public DbSet<EngineInstance> EngineInstances => Set<EngineInstance>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<NotificationPreference> NotificationPreferences => Set<NotificationPreference>();
    public DbSet<StrategyDefinition> StrategyDefinitions => Set<StrategyDefinition>();
    public DbSet<StrategyVersion> StrategyVersions => Set<StrategyVersion>();
    public DbSet<ParameterDefinition> ParameterDefinitions => Set<ParameterDefinition>();
    public DbSet<BacktestRun> BacktestRuns => Set<BacktestRun>();
    public DbSet<Deployment> Deployments => Set<Deployment>();
    public DbSet<ExchangeConnection> ExchangeConnections => Set<ExchangeConnection>();
    public DbSet<WorkspaceSecret> WorkspaceSecrets => Set<WorkspaceSecret>();
    public DbSet<InstrumentCatalog> InstrumentCatalog => Set<InstrumentCatalog>();
    public DbSet<InstrumentSnapshot> InstrumentSnapshots => Set<InstrumentSnapshot>();
    public DbSet<TestnetOrderIntent> TestnetOrderIntents => Set<TestnetOrderIntent>();
    public DbSet<TestnetReconciliationRun> TestnetReconciliationRuns => Set<TestnetReconciliationRun>();
    public DbSet<TestnetAccountCheckpoint> TestnetAccountCheckpoints => Set<TestnetAccountCheckpoint>();
    public DbSet<TelegramLinkIntent> TelegramLinkIntents => Set<TelegramLinkIntent>();
    public DbSet<TelegramConnection> TelegramConnections => Set<TelegramConnection>();
    public DbSet<TelegramDelivery> TelegramDeliveries => Set<TelegramDelivery>();
    public DbSet<PriceAlert> PriceAlerts => Set<PriceAlert>();
    public DbSet<TelegramWebhookUpdate> TelegramWebhookUpdates => Set<TelegramWebhookUpdate>();
    public DbSet<TradingViewConnection> TradingViewConnections => Set<TradingViewConnection>();
    public DbSet<ExternalSignalObservation> ExternalSignalObservations => Set<ExternalSignalObservation>();
    public DbSet<WorkspaceApiToken> WorkspaceApiTokens => Set<WorkspaceApiToken>();
    public DbSet<BacktestEvidenceAttestation> BacktestEvidenceAttestations => Set<BacktestEvidenceAttestation>();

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
            b.Property(x => x.PendingProviderSubscriptionReference).HasMaxLength(256);
            b.HasOne(x => x.Plan).WithMany().HasForeignKey(x => x.SubscriptionPlanId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(x => x.Price).WithMany().HasForeignKey(x => x.PlanPriceId).OnDelete(DeleteBehavior.Restrict);
            ApplyWorkspaceFilter(b);
        });
        builder.Entity<PaymentTransaction>(b =>
        {
            b.HasIndex(x => x.IdempotencyKey).IsUnique();
            b.HasIndex(x => x.ProviderToken).IsUnique().HasFilter("[ProviderToken] IS NOT NULL");
            b.Property(x => x.InitiatedByUserId).HasMaxLength(450);
            b.Property(x => x.Amount).HasPrecision(18, 2);
            ApplyWorkspaceFilter(b);
        });
        builder.Entity<PaymentProviderEvent>(b =>
        {
            b.HasIndex(x => x.EventKey).IsUnique();
            b.HasIndex(x => new { x.WorkspaceId, x.ProviderEventTime });
            b.Property(x => x.ProviderOrderHash).HasMaxLength(64);
        });
        builder.Entity<WorkspaceSubscription>()
            .Property(x => x.LastProviderEventKey).HasMaxLength(64);
        builder.Entity<UsageCounter>(b =>
        {
            b.HasIndex(x => new { x.WorkspaceId, x.Metric, x.PeriodStart }).IsUnique();
            ApplyWorkspaceFilter(b);
        });
        builder.Entity<MarketPreviewRequestWindow>(b =>
        {
            b.HasIndex(x => new { x.WorkspaceId, x.UserKeyHash }).IsUnique();
            b.HasIndex(x => x.WindowStartedAt);
            b.Property(x => x.UserKeyHash).HasMaxLength(64).IsFixedLength();
            ApplyWorkspaceFilter(b);
        });
        builder.Entity<MarketPreviewCacheEntry>(b =>
        {
            b.HasIndex(x => x.CacheKeyHash).IsUnique();
            b.HasIndex(x => x.ExpiresAt);
            b.HasIndex(x => x.FetchLeaseExpiresAt);
            b.Property(x => x.CacheKeyHash).HasMaxLength(64).IsFixedLength();
            b.Property(x => x.PayloadHash).HasMaxLength(64).IsFixedLength();
            b.Property(x => x.FetchLeaseTokenHash).HasMaxLength(64).IsFixedLength();
        });
        builder.Entity<EngineInstance>(b =>
        {
            b.HasIndex(x => x.WorkspaceId);
            ApplyWorkspaceFilter(b);
        });
        builder.Entity<Workspace>()
            .HasOne<EngineInstance>()
            .WithMany()
            .HasForeignKey(x => x.ActiveEngineInstanceId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Entity<AuditLog>(b =>
        {
            b.HasIndex(x => new { x.WorkspaceId, x.CreatedAt, x.Id });
            b.Property(x => x.CorrelationId).HasMaxLength(64);
            b.Property(x => x.ResultCode).HasMaxLength(32);
            ApplyWorkspaceFilter(b);
        });
        builder.Entity<NotificationPreference>(b =>
        {
            b.HasIndex(x => new { x.WorkspaceId, x.Key }).IsUnique();
            b.Property(x => x.Key).HasMaxLength(64);
            b.Property(x => x.TimeZoneId).HasMaxLength(64);
            ApplyWorkspaceFilter(b);
        });
        builder.Entity<StrategyDefinition>(b =>
        {
            b.HasIndex(x => new { x.WorkspaceId, x.Name });
            b.Property(x => x.Name).HasMaxLength(160);
            b.Property(x => x.OwnerUserId).HasMaxLength(450);
            b.HasMany(x => x.Versions).WithOne(x => x.StrategyDefinition)
                .HasForeignKey(x => x.StrategyDefinitionId).OnDelete(DeleteBehavior.Restrict);
            ApplyWorkspaceFilter(b);
        });
        builder.Entity<StrategyVersion>(b =>
        {
            b.HasIndex(x => new { x.StrategyDefinitionId, x.VersionNumber }).IsUnique();
            b.HasIndex(x => new { x.WorkspaceId, x.ConfigHash });
            b.Property(x => x.ConfigHash).HasMaxLength(64).IsFixedLength();
            b.Property(x => x.EngineVersion).HasMaxLength(64);
            b.Property(x => x.CreatedByUserId).HasMaxLength(450);
            b.HasOne(x => x.SupersedesVersion).WithMany().HasForeignKey(x => x.SupersedesVersionId)
                .OnDelete(DeleteBehavior.Restrict);
            ApplyWorkspaceFilter(b);
        });
        builder.Entity<ParameterDefinition>(b =>
        {
            b.HasIndex(x => new { x.Key, x.SchemaVersion }).IsUnique();
            b.Property(x => x.Key).HasMaxLength(96);
            b.Property(x => x.Label).HasMaxLength(160);
            b.Property(x => x.Category).HasMaxLength(96);
            b.Property(x => x.Unit).HasMaxLength(32);
            b.Property(x => x.ServerValidatorKey).HasMaxLength(96);
            b.Property(x => x.ReplacementKey).HasMaxLength(96);
        });
        builder.Entity<BacktestRun>(b =>
        {
            b.HasIndex(x => new { x.WorkspaceId, x.State, x.QueuedAt });
            b.HasIndex(x => new { x.WorkspaceId, x.HoldoutCohortHash, x.State });
            b.HasIndex(x => new { x.WorkspaceId, x.HoldoutFamilyHash, x.State });
            b.HasIndex(x => new { x.WorkspaceId, x.HoldoutScopeHash, x.State });
            b.HasIndex(x => new { x.WorkspaceId, x.HoldoutBoundaryKey, x.State });
            b.HasIndex(x => x.ComparisonGroupId);
            b.Property(x => x.ConfigHash).HasMaxLength(64).IsFixedLength();
            b.Property(x => x.DataHash).HasMaxLength(64).IsFixedLength();
            b.Property(x => x.TradeLedgerHash).HasMaxLength(64).IsFixedLength();
            b.Property(x => x.SignalLedgerHash).HasMaxLength(64).IsFixedLength();
            b.Property(x => x.HoldoutCohortHash).HasMaxLength(64).IsFixedLength();
            b.Property(x => x.HoldoutFamilyHash).HasMaxLength(64).IsFixedLength();
            b.Property(x => x.HoldoutScopeHash).HasMaxLength(64).IsFixedLength();
            b.Property(x => x.HoldoutBoundaryKey).HasMaxLength(256);
            b.Property(x => x.HoldoutInstrumentSet).HasMaxLength(4000);
            b.Property(x => x.EngineVersion).HasMaxLength(64);
            b.Property(x => x.RequestedByUserId).HasMaxLength(450);
            b.HasOne(x => x.StrategyVersion).WithMany().HasForeignKey(x => x.StrategyVersionId)
                .OnDelete(DeleteBehavior.Restrict);
            ApplyWorkspaceFilter(b);
        });
        builder.Entity<Deployment>(b =>
        {
            b.HasIndex(x => new { x.WorkspaceId, x.State, x.Mode });
            b.Property(x => x.Name).HasMaxLength(160);
            b.Property(x => x.CreatedByUserId).HasMaxLength(450);
            b.Property(x => x.ApprovedByUserId).HasMaxLength(450);
            b.Property(x => x.SettlementAsset).HasMaxLength(24);
            b.Property(x => x.RowVersion).IsRowVersion();
            b.HasOne(x => x.StrategyVersion).WithMany().HasForeignKey(x => x.StrategyVersionId)
                .OnDelete(DeleteBehavior.Restrict);
            b.HasOne(x => x.PriorDeployment).WithMany().HasForeignKey(x => x.PriorDeploymentId)
                .OnDelete(DeleteBehavior.Restrict);
            b.HasOne<ExchangeConnection>().WithMany().HasForeignKey(x => x.ExchangeConnectionId)
                .OnDelete(DeleteBehavior.Restrict);
            ApplyWorkspaceFilter(b);
        });
        builder.Entity<ExchangeConnection>(b =>
        {
            b.HasIndex(x => new { x.WorkspaceId, x.Provider, x.Environment })
                .IsUnique()
                .HasFilter("[RevokedAt] IS NULL");
            b.Property(x => x.Provider).HasMaxLength(64);
            b.Property(x => x.AccountLabel).HasMaxLength(160);
            b.Property(x => x.VaultSecretReference).HasMaxLength(512);
            ApplyWorkspaceFilter(b);
        });
        builder.Entity<InstrumentCatalog>(b =>
        {
            b.HasIndex(x => new { x.Provider, x.Environment, x.MarketType, x.Symbol, x.MetadataVersion }).IsUnique();
            b.Property(x => x.Provider).HasMaxLength(64);
            b.Property(x => x.Symbol).HasMaxLength(64);
            b.Property(x => x.BaseAsset).HasMaxLength(32);
            b.Property(x => x.QuoteAsset).HasMaxLength(32);
            b.Property(x => x.SettlementAsset).HasMaxLength(32);
            b.Property(x => x.ContractType).HasMaxLength(64);
            b.Property(x => x.TickSize).HasPrecision(38, 18);
            b.Property(x => x.StepSize).HasPrecision(38, 18);
            b.Property(x => x.MinimumQuantity).HasPrecision(38, 18);
            b.Property(x => x.MinimumNotional).HasPrecision(38, 18);
        });
        builder.Entity<WorkspaceSecret>(b =>
        {
            b.HasIndex(x => new { x.WorkspaceId, x.Purpose, x.RevokedAt });
            b.Property(x => x.Purpose).HasMaxLength(160);
            b.Property(x => x.ProtectedValue).HasMaxLength(8192);
            ApplyWorkspaceFilter(b);
        });
        builder.Entity<InstrumentSnapshot>(b =>
        {
            b.HasIndex(x => new { x.WorkspaceId, x.SnapshotHash }).IsUnique();
            b.Property(x => x.SnapshotHash).HasMaxLength(64).IsFixedLength();
            ApplyWorkspaceFilter(b);
        });
        builder.Entity<TestnetOrderIntent>(b =>
        {
            b.HasIndex(x => new { x.DeploymentId, x.SourceTradeId }).IsUnique();
            b.HasIndex(x => new { x.State, x.NextAttemptAt });
            b.HasIndex(x => x.IdempotencyKey).IsUnique();
            b.HasIndex(x => x.ClientOrderId).IsUnique();
            b.Property(x => x.IdempotencyKey).HasMaxLength(96);
            b.Property(x => x.ClientOrderId).HasMaxLength(36);
            b.Property(x => x.PositionId).HasMaxLength(96);
            b.Property(x => x.Symbol).HasMaxLength(64);
            b.Property(x => x.Side).HasMaxLength(8);
            b.Property(x => x.Action).HasMaxLength(32);
            b.Property(x => x.ExchangeOrderId).HasMaxLength(96);
            b.Property(x => x.LastErrorCode).HasMaxLength(96);
            b.Property(x => x.SourceQuantity).HasPrecision(38, 18);
            b.Property(x => x.RequestedQuantity).HasPrecision(38, 18);
            b.Property(x => x.ReferencePrice).HasPrecision(38, 18);
            b.Property(x => x.ExecutedQuantity).HasPrecision(38, 18);
            b.Property(x => x.AveragePrice).HasPrecision(38, 18);
            b.Property(x => x.FillEvidenceHash).HasMaxLength(64).IsFixedLength();
            b.Property(x => x.CommissionSummaryJson).HasMaxLength(4000);
            b.HasOne<Deployment>().WithMany().HasForeignKey(x => x.DeploymentId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Deployment>().WithMany().HasForeignKey(x => x.SourceDeploymentId).OnDelete(DeleteBehavior.Restrict);
            ApplyWorkspaceFilter(b);
        });
        builder.Entity<TestnetReconciliationRun>(b =>
        {
            b.HasIndex(x => new { x.DeploymentId, x.StartedAt });
            b.Property(x => x.MaximumSlippageBps).HasPrecision(18, 6);
            b.Property(x => x.FailureCode).HasMaxLength(96);
            b.HasOne<Deployment>().WithMany().HasForeignKey(x => x.DeploymentId).OnDelete(DeleteBehavior.Restrict);
            ApplyWorkspaceFilter(b);
        });
        builder.Entity<TestnetAccountCheckpoint>(b =>
        {
            b.HasIndex(x => x.DeploymentId).IsUnique();
            b.HasIndex(x => new { x.WorkspaceId, x.State });
            b.Property(x => x.BaselineHash).HasMaxLength(64).IsFixedLength();
            b.Property(x => x.LatestHash).HasMaxLength(64).IsFixedLength();
            b.Property(x => x.FundingEvidenceHash).HasMaxLength(64).IsFixedLength();
            b.Property(x => x.CapturedByUserId).HasMaxLength(450);
            b.HasOne<Deployment>().WithMany().HasForeignKey(x => x.DeploymentId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<ExchangeConnection>().WithMany().HasForeignKey(x => x.ExchangeConnectionId).OnDelete(DeleteBehavior.Restrict);
            ApplyWorkspaceFilter(b);
        });
        builder.Entity<TelegramLinkIntent>(b =>
        {
            b.HasIndex(x => x.TokenHash).IsUnique();
            b.HasIndex(x => new { x.WorkspaceId, x.ExpiresAt });
            b.Property(x => x.TokenHash).HasMaxLength(64).IsFixedLength();
            b.Property(x => x.RequestedByUserId).HasMaxLength(450);
            b.Property(x => x.ReturnPath).HasMaxLength(256);
            ApplyWorkspaceFilter(b);
        });
        builder.Entity<TelegramConnection>(b =>
        {
            b.HasIndex(x => x.WorkspaceId).IsUnique();
            b.Property(x => x.LinkedByUserId).HasMaxLength(450);
            b.Property(x => x.TelegramChatIdProtected).HasMaxLength(2048);
            b.Property(x => x.TelegramUserIdProtected).HasMaxLength(2048);
            b.Property(x => x.Username).HasMaxLength(64);
            b.Property(x => x.DisplayName).HasMaxLength(160);
            b.Property(x => x.LastErrorCode).HasMaxLength(96);
            ApplyWorkspaceFilter(b);
        });
        builder.Entity<TelegramDelivery>(b =>
        {
            b.HasIndex(x => new { x.WorkspaceId, x.EventKey }).IsUnique();
            b.HasIndex(x => new { x.State, x.NextAttemptAt, x.LeaseExpiresAt });
            b.Property(x => x.EventKey).HasMaxLength(160);
            b.Property(x => x.NotificationKind).HasMaxLength(96);
            b.Property(x => x.TelegramMessageId).HasMaxLength(64);
            b.Property(x => x.RecipientUserId).HasMaxLength(450);
            b.Property(x => x.LastErrorCode).HasMaxLength(96);
            ApplyWorkspaceFilter(b);
        });
        builder.Entity<PriceAlert>(b =>
        {
            b.HasIndex(x => x.RearmedFromId).IsUnique().HasFilter("[RearmedFromId] IS NOT NULL");
            b.HasIndex(x => new { x.WorkspaceId, x.UserId, x.State, x.CreatedAt });
            b.HasIndex(x => new { x.State, x.Symbol });
            b.HasIndex(x => new { x.TelegramRequested, x.TelegramQueueCompletedAt, x.TriggeredAt });
            b.Property(x => x.UserId).HasMaxLength(450);
            b.Property(x => x.Symbol).HasMaxLength(16);
            b.Property(x => x.Price).HasPrecision(28, 8);
            b.Property(x => x.TickSize).HasPrecision(18, 8);
            b.Property(x => x.ObservedPrice).HasPrecision(28, 8);
            b.Property(x => x.TelegramErrorCode).HasMaxLength(96);
            ApplyWorkspaceFilter(b);
        });
        builder.Entity<TelegramWebhookUpdate>(b =>
        {
            b.HasIndex(x => x.UpdateId).IsUnique();
            b.Property(x => x.PayloadHash).HasMaxLength(64).IsFixedLength();
            b.Property(x => x.ResultCode).HasMaxLength(96);
        });
        builder.Entity<TradingViewConnection>(b =>
        {
            b.HasIndex(x => new { x.WorkspaceId, x.State });
            b.Property(x => x.Name).HasMaxLength(96);
            b.Property(x => x.CreatedByUserId).HasMaxLength(450);
            b.HasOne(x => x.StrategyVersion).WithMany().HasForeignKey(x => x.StrategyVersionId)
                .OnDelete(DeleteBehavior.Restrict);
            ApplyWorkspaceFilter(b);
        });
        builder.Entity<ExternalSignalObservation>(b =>
        {
            b.HasIndex(x => new { x.TradingViewConnectionId, x.EventKeyHash }).IsUnique();
            b.HasIndex(x => new { x.WorkspaceId, x.CreatedAt });
            b.Property(x => x.EventKeyHash).HasMaxLength(64).IsFixedLength();
            b.Property(x => x.Symbol).HasMaxLength(40);
            b.Property(x => x.Timeframe).HasMaxLength(8);
            b.Property(x => x.Note).HasMaxLength(300);
            b.Property(x => x.Price).HasPrecision(38, 18);
            b.HasOne(x => x.TradingViewConnection).WithMany().HasForeignKey(x => x.TradingViewConnectionId)
                .OnDelete(DeleteBehavior.Restrict);
            ApplyWorkspaceFilter(b);
        });
        builder.Entity<WorkspaceApiToken>(b =>
        {
            b.HasIndex(x => x.TokenHash).IsUnique();
            b.HasIndex(x => new { x.WorkspaceId, x.RevokedAt, x.ExpiresAt });
            b.Property(x => x.Name).HasMaxLength(96);
            b.Property(x => x.TokenHash).HasMaxLength(64).IsFixedLength();
            b.Property(x => x.DisplayPrefix).HasMaxLength(24);
            b.Property(x => x.CreatedByUserId).HasMaxLength(450);
            ApplyWorkspaceFilter(b);
        });
        builder.Entity<BacktestEvidenceAttestation>(b =>
        {
            b.HasIndex(x => new { x.WorkspaceId, x.BacktestRunId }).IsUnique();
            b.HasIndex(x => x.VerificationHash).IsUnique();
            b.Property(x => x.VerificationHash).HasMaxLength(64).IsFixedLength();
            b.Property(x => x.ProtectedVerificationCode).HasMaxLength(2048);
            b.Property(x => x.SnapshotJson).HasMaxLength(16000);
            b.Property(x => x.IssuedByUserId).HasMaxLength(450);
            b.HasOne<BacktestRun>().WithMany().HasForeignKey(x => x.BacktestRunId).OnDelete(DeleteBehavior.Restrict);
            ApplyWorkspaceFilter(b);
        });

        SeedPlans(builder);
        SeedParameterDefinitions(builder);
    }

    private void ApplyWorkspaceFilter<TEntity>(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<TEntity> builder)
        where TEntity : class, IWorkspaceEntity =>
        builder.HasQueryFilter(x => currentWorkspace.WorkspaceId.HasValue && x.WorkspaceId == currentWorkspace.WorkspaceId.Value);

    private static void SeedPlans(ModelBuilder builder)
    {
        builder.Entity<SubscriptionPlan>().HasData(PlanCatalog.All.Select(plan => new SubscriptionPlan
        {
            Id = plan.Id,
            CreatedAt = PlanCatalog.SeededAt,
            Code = plan.Code,
            Name = plan.Name,
            Description = plan.Description,
            Features = plan.Features,
            MaxWorkers = plan.MaxWorkers,
            MaxTeamMembers = plan.MaxTeamMembers,
            MaxUniverseSize = plan.MaxUniverseSize,
            ReportRetentionDays = plan.ReportRetentionDays,
            DisplayOrder = plan.DisplayOrder
        }));
        builder.Entity<PlanPrice>().HasData(PlanCatalog.All.SelectMany(plan => plan.Prices.Select(price => new PlanPrice
        {
            Id = price.Id,
            CreatedAt = PlanCatalog.SeededAt,
            SubscriptionPlanId = plan.Id,
            Interval = price.Interval,
            Amount = price.Amount,
            Currency = price.Currency,
            TrialDays = price.TrialDays
        })));
    }

    private static void SeedParameterDefinitions(ModelBuilder builder)
    {
        var seededAt = new DateTimeOffset(2026, 8, 31, 0, 0, 0, TimeSpan.Zero);
        builder.Entity<ParameterDefinition>().HasData(
            Parameter("01", "selected_instruments", "İşlem çiftleri", "Baz ve kotasyon varlıkları; USDT zorunlu değildir.", "Evren", 10, ParameterDataType.InstrumentSet, "[\"BTC/TRY\",\"ETH/USDC\"]", ParameterExposureTier.Simple, PlanFeature.PaperTrading, seededAt),
            Parameter("02", "signal_timeframe", "Sinyal zaman dilimi", "Giriş kararının üretildiği kapanmış mum aralığı.", "Zaman", 20, ParameterDataType.Enum, "\"1h\"", ParameterExposureTier.Simple, PlanFeature.PaperTrading, seededAt, "[\"15m\",\"1h\",\"4h\",\"1d\"]"),
            Parameter("03", "regime_timeframe", "Rejim zaman dilimi", "Piyasa yön filtresinin zaman aralığı.", "Zaman", 30, ParameterDataType.Enum, "\"4h\"", ParameterExposureTier.Simple, PlanFeature.PaperTrading, seededAt, "[\"1h\",\"4h\",\"1d\"]"),
            Parameter("04", "allowed_directions", "İşlem yönü", "Long ve/veya short yönleri.", "Yön", 40, ParameterDataType.Enum, "[\"LONG\",\"SHORT\"]", ParameterExposureTier.Simple, PlanFeature.PaperTrading, seededAt, "[\"LONG\",\"SHORT\"]"),
            Parameter("05", "risk_per_trade", "İşlem başına risk", "Tek bir stop gerçekleştiğinde hedeflenen azami portföy riski.", "Risk", 50, ParameterDataType.Decimal, "0.01", ParameterExposureTier.Simple, PlanFeature.PaperTrading, seededAt, minimum: "0.005", maximum: "0.02", step: "0.001", unit: "%"),
            Parameter("06", "max_positions", "Azami açık pozisyon", "Aynı anda taşınabilecek pozisyon sayısı.", "Risk", 60, ParameterDataType.Integer, "2", ParameterExposureTier.Simple, PlanFeature.PaperTrading, seededAt, minimum: "1", maximum: "20", step: "1"),
            Parameter("07", "max_total_risk", "Toplam açık risk", "Tüm açık stop risklerinin portföye oranı.", "Risk", 70, ParameterDataType.Decimal, "0.02", ParameterExposureTier.Expert, PlanFeature.StrategyLab, seededAt, minimum: "0.005", maximum: "0.10", step: "0.005", unit: "%"),
            Parameter("08", "max_drawdown", "Maksimum drawdown", "Motorun risk durdurmasına gireceği portföy düşüşü.", "Risk", 80, ParameterDataType.Decimal, "0.10", ParameterExposureTier.Simple, PlanFeature.PaperTrading, seededAt, "[0.05,0.075,0.10]", "0.05", "0.10", "0.025", "%"),
            Parameter("09", "stop_atr_multiplier", "Stop ATR çarpanı", "Başlangıç stop mesafesinin volatilite katsayısı.", "Çıkış", 90, ParameterDataType.Decimal, "1.5", ParameterExposureTier.Simple, PlanFeature.PaperTrading, seededAt, "[1.2,1.5,2.0]", "1", "3", "0.1", "ATR"),
            Parameter("10", "tp1_r_multiple", "İlk kâr alma", "İlk kısmi çıkışın risk katsayısı.", "Çıkış", 100, ParameterDataType.Decimal, "1.5", ParameterExposureTier.Simple, PlanFeature.PaperTrading, seededAt, "[1,1.5,2,3]", "1", "3", "0.1", "R"),
            Parameter("11", "trailing_atr_multiplier", "Trailing ATR çarpanı", "Takip eden stop mesafesinin volatilite katsayısı.", "Çıkış", 110, ParameterDataType.Decimal, "2.4", ParameterExposureTier.Simple, PlanFeature.PaperTrading, seededAt, "[1.5,2,2.4,3]", "1", "4", "0.1", "ATR"),
            Parameter("12", "cooldown_bars", "Bekleme süresi", "Kapanış sonrası aynı coin için beklenecek mum sayısı.", "Risk", 120, ParameterDataType.Integer, "2", ParameterExposureTier.Expert, PlanFeature.StrategyLab, seededAt, minimum: "0", maximum: "8", step: "1", unit: "mum"),
            Parameter("13", "adx_threshold", "ADX eşiği", "Trend gücü filtresinin alt sınırı.", "İndikatör", 130, ParameterDataType.Decimal, "22", ParameterExposureTier.Expert, PlanFeature.StrategyLab, seededAt, minimum: "12", maximum: "35", step: "1"),
            Parameter("14", "min_quote_volume", "Asgari ortalama mum hacmi", "Son 20 sinyal mumunun kotasyon varlığı cinsinden ortalama hacim eşiği; otomatik kur dönüşümü değildir.", "Likidite", 140, ParameterDataType.Decimal, "5000000", ParameterExposureTier.Simple, PlanFeature.PaperTrading, seededAt, minimum: "0.00000001", maximum: "1000000000", step: "0.00000001"),
            Parameter("15", "taker_fee_rate", "İşlem ücreti", "Borsa ve hesap kademesinden otomatik alınan ücret.", "Maliyet", 150, ParameterDataType.Decimal, "0.00075", ParameterExposureTier.Automatic, PlanFeature.PaperTrading, seededAt, unit: "%"),
            Parameter("16", "spread_bps", "Spread varsayımı", "Borsa/order-book kaynağından alınan alış-satış farkı.", "Maliyet", 160, ParameterDataType.Decimal, "2", ParameterExposureTier.Automatic, PlanFeature.PaperTrading, seededAt, unit: "bps"),
            Parameter("17", "slippage_bps", "Slippage varsayımı", "Backtest ve paper emir kayması varsayımı.", "Maliyet", 170, ParameterDataType.Decimal, "5", ParameterExposureTier.Expert, PlanFeature.StrategyLab, seededAt, minimum: "0", maximum: "100", step: "0.5", unit: "bps"),
            Parameter("18", "funding_interval_hours", "Funding aralığı", "Sözleşme ve veri kaynağından otomatik gelir.", "Maliyet", 180, ParameterDataType.Integer, "8", ParameterExposureTier.Automatic, PlanFeature.PaperTrading, seededAt, unit: "saat"),
            Parameter("19", "initial_capital", "Paper başlangıç bakiyesi", "Seçilen settlement varlığı cinsinden sanal başlangıç bakiyesi.", "Portföy", 190, ParameterDataType.Decimal, "1000", ParameterExposureTier.Simple, PlanFeature.PaperTrading, seededAt, minimum: "0.00000001", maximum: "100000000", step: "0.00000001"),
            Parameter("20", "max_hold_hours", "Maksimum tutma", "Bir pozisyonun açık kalabileceği azami süre.", "Çıkış", 200, ParameterDataType.Duration, "72", ParameterExposureTier.Simple, PlanFeature.PaperTrading, seededAt, "[24,48,72,120]", "24", "120", "24", "saat"),
            Parameter("21", "target_position_allocation", "Hedef tahsis", "Coin başına hedeflenen portföy tahsisi.", "Risk", 210, ParameterDataType.Decimal, "0.45", ParameterExposureTier.Simple, PlanFeature.PaperTrading, seededAt, "[0.15,0.30,0.45]", "0.15", "0.45", "0.15", "%"),
            Parameter("22", "max_symbol_notional", "Sembol tavanı", "Tek coinin erişebileceği azami nominal oran.", "Risk", 220, ParameterDataType.Decimal, "0.50", ParameterExposureTier.Simple, PlanFeature.PaperTrading, seededAt, "[0.20,0.35,0.50]", "0.20", "1", "0.05", "%"),
            Parameter("23", "max_gross_notional", "Brüt pozisyon tavanı", "Tüm açık pozisyonların toplam nominal tavanı.", "Risk", 230, ParameterDataType.Decimal, "0.90", ParameterExposureTier.Expert, PlanFeature.StrategyLab, seededAt, minimum: "0.25", maximum: "1", step: "0.05", unit: "%"),
            Parameter("24", "daily_loss_limit", "Günlük kayıp sınırı", "Günlük net kayıp bu orana ulaştığında yeni girişleri durdurur.", "Risk", 240, ParameterDataType.Decimal, "0.025", ParameterExposureTier.Simple, PlanFeature.PaperTrading, seededAt, "[0.01,0.015,0.025]", "0.01", "0.025", "0.005", "%"),
            Parameter("25", "max_consecutive_losses", "Ardışık kayıp sınırı", "Ardışık net kayıp sonrasında yeni girişleri durdurur.", "Risk", 250, ParameterDataType.Integer, "4", ParameterExposureTier.Simple, PlanFeature.PaperTrading, seededAt, "[3,4,5]", "3", "5", "1"),
            Parameter("26", "tp1_fraction", "İlk hedef kapanış oranı", "TP1'de kapatılacak pozisyon oranı.", "Çıkış", 260, ParameterDataType.Decimal, "0.40", ParameterExposureTier.Simple, PlanFeature.PaperTrading, seededAt, "[0.25,0.40,0.50,0.75]", "0.25", "0.75", "0.05", "%"),
            Parameter("27", "max_cluster_risk", "Cluster riski", "Korelasyon grubunun toplam stop riski.", "Risk", 270, ParameterDataType.Decimal, "0.01", ParameterExposureTier.Expert, PlanFeature.StrategyLab, seededAt, minimum: "0.005", maximum: "0.02", step: "0.001", unit: "%"),
            Parameter("28", "max_cluster_positions", "Cluster pozisyonu", "Aynı korelasyon grubundaki açık pozisyon sayısı.", "Risk", 280, ParameterDataType.Integer, "1", ParameterExposureTier.Expert, PlanFeature.StrategyLab, seededAt, "[1,2]", "1", "2", "1"),
            Parameter("29", "atr_period", "ATR periyodu", "Volatilite ölçüm penceresi.", "İndikatör", 290, ParameterDataType.Integer, "20", ParameterExposureTier.Expert, PlanFeature.StrategyLab, seededAt, minimum: "10", maximum: "50", step: "1"),
            Parameter("30", "adx_period", "ADX periyodu", "Trend gücü ölçüm penceresi.", "İndikatör", 300, ParameterDataType.Integer, "14", ParameterExposureTier.Expert, PlanFeature.StrategyLab, seededAt, minimum: "7", maximum: "30", step: "1"),
            Parameter("31", "efficiency_threshold", "Efficiency eşiği", "Temel trend verimliliği alt sınırı.", "İndikatör", 310, ParameterDataType.Decimal, "0.18", ParameterExposureTier.Expert, PlanFeature.StrategyLab, seededAt, minimum: "0.10", maximum: "0.60", step: "0.01"),
            Parameter("32", "continuation_adx_threshold", "Continuation ADX", "Devam girişlerinde temel ADX'ten düşük olamayan eşik.", "İndikatör", 320, ParameterDataType.Decimal, "22", ParameterExposureTier.Expert, PlanFeature.StrategyLab, seededAt, minimum: "12", maximum: "45", step: "1"),
            Parameter("33", "continuation_efficiency_threshold", "Continuation efficiency", "Devam girişlerinin verimlilik eşiği.", "İndikatör", 330, ParameterDataType.Decimal, "0.40", ParameterExposureTier.Expert, PlanFeature.StrategyLab, seededAt, minimum: "0.10", maximum: "0.80", step: "0.01"),
            Parameter("34", "continuation_momentum_atr", "Continuation momentum", "Devam girişlerinin ATR momentum eşiği.", "İndikatör", 340, ParameterDataType.Decimal, "0.25", ParameterExposureTier.Expert, PlanFeature.StrategyLab, seededAt, minimum: "0.10", maximum: "1", step: "0.05", unit: "ATR"),
            Parameter("35", "breakout_lookback", "Breakout lookback", "Kırılım ölçüm penceresi.", "İndikatör", 350, ParameterDataType.Integer, "20", ParameterExposureTier.Expert, PlanFeature.StrategyLab, seededAt, minimum: "5", maximum: "100", step: "1", unit: "mum"),
            Parameter("36", "trigger_volume_ratio", "Hacim tetik oranı", "Ortalama hacme göre minimum tetik oranı.", "İndikatör", 360, ParameterDataType.Decimal, "1.05", ParameterExposureTier.Expert, PlanFeature.StrategyLab, seededAt, minimum: "0.8", maximum: "3", step: "0.05"),
            Parameter("37", "max_extension_atr", "Maksimum uzama", "Kırılım girişinin trendden uzaklaşma tavanı.", "İndikatör", 370, ParameterDataType.Decimal, "2.75", ParameterExposureTier.Expert, PlanFeature.StrategyLab, seededAt, minimum: "1", maximum: "5", step: "0.1", unit: "ATR"),
            Parameter("38", "regime_atr_floor_ratio", "Rejim ATR tabanı", "Rejim volatilitesi alt oranı.", "İndikatör", 380, ParameterDataType.Decimal, "0.50", ParameterExposureTier.Expert, PlanFeature.StrategyLab, seededAt, minimum: "0.25", maximum: "1.5", step: "0.05"),
            Parameter("39", "beta_min", "Minimum beta", "Benchmark duyarlılığı alt sınırı.", "Likidite", 390, ParameterDataType.Decimal, "0.60", ParameterExposureTier.Expert, PlanFeature.StrategyLab, seededAt, minimum: "0", maximum: "1.5", step: "0.05"),
            Parameter("40", "beta_max", "Maksimum beta", "Benchmark duyarlılığı üst sınırı.", "Likidite", 400, ParameterDataType.Decimal, "2.20", ParameterExposureTier.Expert, PlanFeature.StrategyLab, seededAt, minimum: "1", maximum: "3", step: "0.05"),
            Parameter("41", "max_atr_pct", "Maksimum ATR", "Aşırı volatil coinleri eleme tavanı.", "Likidite", 410, ParameterDataType.Decimal, "4.8", ParameterExposureTier.Expert, PlanFeature.StrategyLab, seededAt, minimum: "2", maximum: "8", step: "0.1", unit: "%"),
            Parameter("42", "min_net_r_multiple", "Minimum net R", "Maliyet sonrası minimum risk/getiri oranı.", "Maliyet", 420, ParameterDataType.Decimal, "1", ParameterExposureTier.Expert, PlanFeature.StrategyLab, seededAt, minimum: "0.75", maximum: "2", step: "0.05", unit: "R"),
            Parameter("43", "universe_size", "Coin evreni büyüklüğü", "Plan sınırını aşmadan kullanılacak coin sayısı.", "Evren", 430, ParameterDataType.Integer, "20", ParameterExposureTier.Simple, PlanFeature.PaperTrading, seededAt, minimum: "1", maximum: "50", step: "1"),
            Parameter("44", "universe_lookback_days", "Evren hacim penceresi", "Likidite sıralamasının geriye bakış günü.", "Evren", 440, ParameterDataType.Integer, "30", ParameterExposureTier.Expert, PlanFeature.StrategyLab, seededAt, minimum: "14", maximum: "90", step: "1", unit: "gün"),
            Parameter("45", "market_type", "Piyasa türü", "Spot veya perpetual işlem pazarı.", "Piyasa", 450, ParameterDataType.Enum, "\"spot\"", ParameterExposureTier.Simple, PlanFeature.PaperTrading, seededAt, "[\"spot\",\"perpetual\"]"),
            Parameter("46", "quote_asset", "Kotasyon varlığı", "Borsada fiyatın ifade edildiği varlık; USDT zorunlu değildir.", "Piyasa", 460, ParameterDataType.String, "\"TRY\"", ParameterExposureTier.Simple, PlanFeature.PaperTrading, seededAt),
            Parameter("47", "settlement_asset", "Settlement varlığı", "PnL ve maliyetlerin muhasebeleştirildiği borsa varlığı.", "Piyasa", 470, ParameterDataType.String, "\"TRY\"", ParameterExposureTier.Automatic, PlanFeature.PaperTrading, seededAt),
            Parameter("48", "benchmark_symbol", "Benchmark", "Piyasa ve quote varlığına uygun rejim referansı.", "Piyasa", 480, ParameterDataType.String, "\"BTCTRY\"", ParameterExposureTier.Automatic, PlanFeature.PaperTrading, seededAt),
            Parameter("49", "dynamic_universe", "Dinamik evren", "Seçili çiftler içinde likidite/veri filtresi uygular.", "Evren", 490, ParameterDataType.Boolean, "true", ParameterExposureTier.Simple, PlanFeature.PaperTrading, seededAt),
            Parameter("50", "gap_slippage_pct", "Gap kayması", "Boşluklu çıkışlarda veri kaynağından hesaplanan ek kayma.", "Maliyet", 500, ParameterDataType.Decimal, "0", ParameterExposureTier.Automatic, PlanFeature.PaperTrading, seededAt, unit: "%"),
            Parameter("51", "excluded_instruments", "Denylist", "Seçili snapshot içinde hiçbir koşulda işlem yapılmayacak çiftler.", "Evren", 510, ParameterDataType.InstrumentSet, "[]", ParameterExposureTier.Simple, PlanFeature.PaperTrading, seededAt),
            Parameter("52", "daily_loss_halt_hours", "Günlük durdurma süresi", "Günlük kayıp sınırı sonrasında yeni girişlerin duracağı süre.", "Risk", 520, ParameterDataType.Duration, "24", ParameterExposureTier.Expert, PlanFeature.StrategyLab, seededAt, minimum: "12", maximum: "48", step: "1", unit: "saat")
        );
    }

    private static ParameterDefinition Parameter(
        string suffix, string key, string label, string description, string category, int order,
        ParameterDataType dataType, string defaultJson, ParameterExposureTier tier, PlanFeature feature,
        DateTimeOffset createdAt, string? allowed = null, string? minimum = null, string? maximum = null,
        string? step = null, string? unit = null) => new()
        {
            Id = Guid.Parse($"30000000-0000-0000-0000-0000000000{suffix}"), CreatedAt = createdAt,
            Key = key, SchemaVersion = 1, Label = label, Description = description, Category = category,
            DisplayOrder = order, DataType = dataType, DefaultValueJson = defaultJson, AllowedValuesJson = allowed,
            MinimumValueJson = minimum, MaximumValueJson = maximum, StepValueJson = step, Unit = unit,
            ExposureTier = tier, RequiredPlanFeature = feature, RequiresBacktest = tier is not ParameterExposureTier.Automatic,
            RequiresPaperRestart = key is "selected_instruments" or "signal_timeframe" or "regime_timeframe"
        };
}
