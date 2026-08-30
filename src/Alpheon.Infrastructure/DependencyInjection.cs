using Alpheon.Application;
using Alpheon.Infrastructure.Engine;
using Alpheon.Infrastructure.Payments;
using Alpheon.Infrastructure.Persistence;
using Alpheon.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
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
        services.AddHostedService<PythonEngineProcessHostedService>();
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
        services.AddScoped<IPaymentWebhookProcessor, PaymentWebhookProcessor>();
        services.AddScoped<IPaymentReconciliationService, PaymentReconciliationService>();
        services.AddScoped<IWorkspaceService, WorkspaceService>();
        services.AddScoped<IBillingPortalService, BillingPortalService>();
        return services;
    }
}
