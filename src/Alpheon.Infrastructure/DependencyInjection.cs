using Alpheon.Application;
using Alpheon.Infrastructure.Engine;
using Alpheon.Infrastructure.Email;
using Alpheon.Infrastructure.Payments;
using Alpheon.Infrastructure.Persistence;
using Alpheon.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Alpheon.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddAlpheonInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration,
        string contentRootPath)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("ConnectionStrings:DefaultConnection tanımlanmalıdır.");
        services.AddScoped<ICurrentWorkspace, CurrentWorkspace>();
        services.AddMemoryCache();
        services.AddAlpheonTrainingMarketDemo(configuration, contentRootPath);
        services.AddAlpheonMarketFlow(contentRootPath);
        services.AddHttpClient(PriceAlertMarketClient.HttpClientName, client =>
        {
            client.BaseAddress = new Uri("https://fapi.binance.com");
            client.Timeout = TimeSpan.FromSeconds(5);
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false }).RemoveAllLoggers();
        services.AddSingleton<PriceAlertMarketClient>();
        services.AddOptions<PriceAlertStreamOptions>().Bind(configuration.GetSection(PriceAlertStreamOptions.SectionName))
            .Validate(options => options.IsValid(), "Fiyat alarmı akış ayarları geçersiz.").ValidateOnStart();
        services.AddSingleton<PriceAlertStream>();
        services.AddSingleton<PriceAlertMonitor>();
        services.AddScoped<IPriceAlertService, PriceAlertService>();
        services.AddHostedService<PriceAlertWorker>();
        services.AddScoped<IMarketPreviewSharedStore, SqlMarketPreviewSharedStore>();
        services.AddScoped<MarketPreviewCoordinator>();
        services.AddDbContextFactory<ApplicationDbContext>(options => options.UseSqlServer(connectionString, sql =>
        {
            // SQL Server bağlantısı kısa süreli ağ/SSPI dalgalanmalarında kayıt akışını
            // gereksiz yere düşürmesin. Kalıcı kimlik/yetki hataları yine tekrar denenmez.
            sql.EnableRetryOnFailure(
                maxRetryCount: 3,
                maxRetryDelay: TimeSpan.FromSeconds(3),
                errorNumbersToAdd: null);
            sql.CommandTimeout(30);
        }), ServiceLifetime.Scoped);
        services.Configure<PythonEngineOptions>(configuration.GetSection(PythonEngineOptions.SectionName));
        services.PostConfigure<PythonEngineOptions>(options =>
            PythonEngineApiKeyStore.Configure(options, contentRootPath));
        services.AddHttpClient(PythonEngineProcessHostedService.HealthClientName, client =>
            client.Timeout = TimeSpan.FromSeconds(2));
        services.AddHttpClient(TelegramIntegrationService.HttpClientName, (provider, client) =>
        {
            var options = provider.GetRequiredService<IOptions<PythonEngineOptions>>().Value.Telegram;
            client.BaseAddress = new Uri(options.ApiBaseUrl.TrimEnd('/') + '/');
            client.Timeout = TimeSpan.FromSeconds(10);
        }).RemoveAllLoggers();
        services.AddHttpClient(InstrumentCatalogService.HttpClientName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(20);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Alpheon-Catalog/1.0");
        }).RemoveAllLoggers();
        services.AddHttpClient(ExchangeConnectionService.HttpClientName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(15);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Alpheon-Testnet/1.0");
        }).RemoveAllLoggers();
        services.AddHostedService<PythonEngineProcessHostedService>();
        services.AddHostedService<TelegramDeliveryWorker>();
        services.AddHostedService<InstrumentCatalogRefreshWorker>();
        services.AddHostedService<BacktestJobWorker>();
        services.AddHostedService<BacktestArtifactRetentionWorker>();
        services.AddHostedService<PaperDeploymentWorker>();
        services.AddHostedService<TestnetExecutionWorker>();
        services.AddHostedService<PaymentReconciliationWorker>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<SmtpEmailDispatcher>();
        services.AddSingleton<ITeamInvitationEmailSender, SmtpTeamInvitationEmailSender>();
        services.AddHealthChecks()
            .AddCheck<DatabaseReadinessHealthCheck>("database", failureStatus: HealthStatus.Unhealthy, tags: ["ready"]);
        services.AddScoped<IEngineRouteResolver, WorkspaceEngineRouteResolver>();
        services.AddScoped<IAuditWriter, AuditWriter>();
        services.AddScoped<IAuditTrailService, AuditTrailService>();
        services.AddScoped<IOperationalHealthService, OperationalHealthService>();
        services.AddHttpClient<IEngineClient, PythonEngineClient>((provider, client) =>
        {
            var options = provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<PythonEngineOptions>>().Value;
            client.Timeout = TimeSpan.FromSeconds(Math.Clamp(options.TimeoutSeconds, 2, 30));
        });
        services.Configure<IyzicoOptions>(configuration.GetSection(IyzicoOptions.SectionName));
        services.AddHttpClient<IyzicoSubscriptionGateway>(client => client.Timeout = TimeSpan.FromSeconds(30));
        services.AddScoped<IPaymentGateway>(provider => provider.GetRequiredService<IyzicoSubscriptionGateway>());
        services.AddScoped<ISubscriptionService, SubscriptionService>();
        services.AddScoped<IEntitlementService, EntitlementService>();
        services.AddScoped<IUsageMeter, UsageMeter>();
        services.AddScoped<ITeamService, TeamService>();
        services.AddScoped<IPaymentWebhookProcessor, PaymentWebhookProcessor>();
        services.AddScoped<IPaymentReconciliationService, PaymentReconciliationService>();
        services.AddScoped<IWorkspaceService, WorkspaceService>();
        services.AddScoped<IBillingPortalService, BillingPortalService>();
        services.AddScoped<INotificationPreferenceService, NotificationPreferenceService>();
        services.AddScoped<IStrategyCatalogService, StrategyCatalogService>();
        services.AddScoped<IInstrumentCatalogService, InstrumentCatalogService>();
        services.AddScoped<IStrategyOperationsService, StrategyOperationsService>();
        services.AddScoped<IBacktestArtifactService, BacktestArtifactService>();
        services.AddScoped<IUncertaintyService, UncertaintyService>();
        services.AddHttpClient<IWorkspaceRiskService, WorkspaceRiskService>(client => client.Timeout = TimeSpan.FromSeconds(8))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false }).RemoveAllLoggers();
        services.AddHttpClient<IDriftAnalysisService, DriftAnalysisService>(client => client.Timeout = TimeSpan.FromSeconds(20))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false }).RemoveAllLoggers();
        services.AddScoped<IBacktestPdfReportService, BacktestPdfReportService>();
        services.AddScoped<IBacktestEvidenceAttestationService, BacktestEvidenceAttestationService>();
        services.AddScoped<IExchangeConnectionService, ExchangeConnectionService>();
        services.AddScoped<ITestnetCredentialResolver, TestnetCredentialResolver>();
        services.AddScoped<ITestnetExchangeGateway, BinanceTestnetExchangeGateway>();
        services.AddScoped<ITestnetExecutionService, TestnetExecutionService>();
        services.AddScoped<ITestnetReconciliationService, TestnetReconciliationService>();
        services.AddScoped<ITestnetAccountCheckpointService, TestnetAccountCheckpointService>();
        services.AddScoped<ITelegramIntegrationService, TelegramIntegrationService>();
        services.AddSingleton<ITelegramWebhookAuthenticator, TelegramWebhookAuthenticator>();
        services.AddScoped<ITradingViewIntegrationService, TradingViewIntegrationService>();
        services.AddSingleton<ITradingViewWebhookAuthenticator, TradingViewWebhookAuthenticator>();
        services.AddScoped<IWorkspaceApiTokenService, WorkspaceApiTokenService>();
        return services;
    }
}
