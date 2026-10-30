using System.Reflection;
using Alpheon.Application;
using Alpheon.Domain;
using Microsoft.Extensions.FileProviders;
using Alpheon.UiPreview;
using Alpheon.Infrastructure.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using System.Security.Claims;
using System.Text.Encodings.Web;

// Standalone fixture host: never registers production infrastructure, credentials, SQL or workers.
var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddConsole();
builder.WebHost.UseUrls("http://127.0.0.1:5199");
builder.WebHost.UseStaticWebAssets();
builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
// The framework key-ring warmup also needs an isolated repository, even with an ephemeral provider.
builder.Services.Configure<Microsoft.AspNetCore.DataProtection.KeyManagement.KeyManagementOptions>(options =>
    options.XmlRepository = new PreviewKeyRepository());
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddScoped<AuthenticationStateProvider, PreviewAuthenticationStateProvider>();
builder.Services.AddAuthentication("Preview").AddScheme<AuthenticationSchemeOptions, PreviewAuthenticationHandler>("Preview", _ => { });
builder.Services.AddAuthorization();
var fixtureId = Guid.Parse("11111111-1111-1111-1111-111111111111");
var remainingLoadFailures = builder.Configuration["ALPHEON_PREVIEW_FAIL_FIRST_LOAD"] == "1" ? 1 : 0;
var testnetAccessScenario = builder.Configuration["ALPHEON_PREVIEW_TESTNET_ACCESS"];
builder.Services.AddSingleton(FixtureProxy.For<IWorkspaceExecutionContextAccessor>((_, _) =>
    Task.FromResult(new WorkspaceExecutionContext(fixtureId, "Sentetik önizleme", "fixture", WorkspaceRole.Owner))));
builder.Services.AddSingleton(FixtureProxy.For<IExchangeConnectionService>((method, _) => method.Name switch
{
    "ListAsync" => Interlocked.Exchange(ref remainingLoadFailures, 0) == 1
        ? Task.FromException<IReadOnlyList<ExchangeConnectionSummary>>(new InvalidOperationException("synthetic-private-load-error"))
        : Task.FromResult<IReadOnlyList<ExchangeConnectionSummary>>([]),
    "ConnectTestnetAsync" when testnetAccessScenario == "expired" =>
        Task.FromException<ExchangeConnectionSummary>(new PlanFeatureRequiredException(PlanFeature.ExchangeTestnet)),
    _ => throw new InvalidOperationException("Önizlemede bağlantı veya dış işlem yapılamaz.")
}));
builder.Services.AddSingleton<ITestnetExecutionService>(new FixtureHistory(Guid.Parse("22222222-2222-2222-2222-222222222222")));
builder.Services.AddSingleton<ITestnetReconciliationService, FixtureReconciliation>();
builder.Services.AddSingleton<ITestnetAccountCheckpointService, FixtureAccountCheckpoints>();
PreviewFixtures.Register(builder.Services);
var usabilityFixture = builder.Configuration["ALPHEON_PREVIEW_USABILITY_FIXTURE"] == "1" ? new UsabilityFixtures() : null;
usabilityFixture?.Register(builder.Services);
var credentialEvidence = builder.Configuration["ALPHEON_PREVIEW_TESTNET_CREDENTIALS"] == "1"
    ? new FixtureSpotTestnetConnections() : null;
if (credentialEvidence is not null)
    builder.Services.AddSingleton<IExchangeConnectionService>(credentialEvidence);
if (testnetAccessScenario == "denied")
    builder.Services.AddSingleton(FixtureProxy.For<IEntitlementService>((method, args) => method.Name == "HasFeatureAsync"
        ? Task.FromResult(args?[1] is not PlanFeature feature || (feature & PlanFeature.ExchangeTestnet) == 0)
        : throw new InvalidOperationException("Önizlemede plan değiştirilemez.")));
builder.Services.AddSingleton<IWorkspaceRiskService, PortfolioFixtures>();
builder.Services.AddSingleton<IUncertaintyService, PortfolioFixtures>();
// Public data is read only after the user starts a real-data demo or a flow recording.
builder.Services.AddAlpheonTrainingMarketDemo(builder.Configuration, builder.Environment.ContentRootPath);
builder.Services.AddAlpheonMarketFlow(builder.Environment.ContentRootPath);
builder.Services.AddSingleton(FixtureProxy.For<IPriceAlertService>((method, args) => method.Name == "GetChartAsync"
    ? Task.FromResult(new PriceAlertChart((string)args![0]!, [], false, false, "Sentetik önizleme · Kalıcı alarm SQL kabul ortamında doğrulanır."))
    : throw new InvalidOperationException("Sentetik önizlemede kalıcı alarm kaydedilemez.")));
if (builder.Configuration["ALPHEON_PREVIEW_FLOW_FIXTURE"] == "1")
{
    var evidence = Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, "../../.playwright-mcp/multi-symbol-evidence"));
    var recordingRoot = Path.Combine(evidence, "ui-recordings-" + Guid.NewGuid().ToString("N"));
    builder.Services.AddScoped<IMarketFlowService>(sp => new MarketFlowService(new HttpClient(new FlowSourceFixtureHandler(evidence)),
        sp.GetRequiredService<IWorkspaceExecutionContextAccessor>(), recordingRoot));
}
var depthFixture = builder.Configuration["ALPHEON_PREVIEW_DEPTH_FIXTURE"] == "1" ? new DepthSourceFixtureHandler() : null;
if (depthFixture is not null)
{
    var directory = builder.Configuration["ALPHEON_DEPTH_EVIDENCE"] ?? Path.Combine(builder.Environment.ContentRootPath, "App_Data", "DepthFixture");
    builder.Services.AddSingleton<IMarketFlowService>(sp => new MarketFlowService(new HttpClient(depthFixture) { Timeout = TimeSpan.FromSeconds(2) },
        sp.GetRequiredService<IWorkspaceExecutionContextAccessor>(), directory, captureDepth: true));
}
else if (builder.Configuration["ALPHEON_DEPTH_EVIDENCE"] is { Length: > 0 } publicRecordingRoot)
{
    builder.Services.AddScoped<IMarketFlowService>(sp => new MarketFlowService(sp.GetRequiredService<IHttpClientFactory>().CreateClient("MarketFlow"),
        sp.GetRequiredService<IWorkspaceExecutionContextAccessor>(), publicRecordingRoot, captureDepth: true, streamDepth: true));
}
var app = builder.Build();
if (usabilityFixture is not null)
    app.MapPost("/usability-evidence/{area}/{value}", (string area, string value) =>
        usabilityFixture.Set(area, value) ? Results.Ok() : Results.BadRequest());
if (depthFixture is not null)
{
    app.MapGet("/depth-evidence/current", (IMarketFlowService service) => Results.Json(service.Snapshot));
    app.MapGet("/depth-evidence/requests", () => Results.Json(depthFixture.Requests.ToArray()));
    app.MapPost("/depth-evidence/mode/{mode}", (string mode) => { depthFixture.SetMode(mode); return Results.Ok(); });
}
if (credentialEvidence is not null)
    app.MapGet("/testnet-credential-evidence", () => Results.Json(new { requests = credentialEvidence.Requests.ToArray(), capabilities = credentialEvidence.Capabilities }));
var repo = Path.GetFullPath(Path.Combine(app.Environment.ContentRootPath, "../.."));
app.MapGet("/imbalance-evidence/reference", () => Results.File(Path.Combine(repo, ".playwright-mcp/imbalance-evidence/reference.json"), "application/json"));
app.MapGet("/vwap-evidence/reference", () => Results.File(Path.Combine(repo, ".playwright-mcp/vwap-evidence/reference.json"), "application/json"));
app.MapGet("/cvd-evidence/reference", () => Results.File(Path.Combine(repo, ".playwright-mcp/cvd-evidence/reference.json"), "application/json"));
app.MapGet("/cvd-evidence/gap", () => Results.File(Path.Combine(repo, ".playwright-mcp/cvd-evidence/gap-snapshot.json"), "application/json"));
app.MapGet("/cvd-evidence/retry", () => Results.File(Path.Combine(repo, ".playwright-mcp/cvd-evidence/retry-snapshot.json"), "application/json"));
app.MapGet("/volume-profile-evidence/reference", () =>
{
    var path = Path.Combine(repo, ".playwright-mcp/volume-profile-evidence/reference.json");
    return File.Exists(path) ? Results.File(path, "application/json") : Results.NotFound();
});
app.MapGet("/flow-evidence/snapshot", () =>
{
    var path = Path.Combine(repo, ".playwright-mcp/market-flow-evidence/recorded-snapshot.json");
    return File.Exists(path) ? Results.File(path, "application/json") : Results.NotFound();
});
// Read-only evidence generated explicitly by tools/prepare_real_chart_evidence.py.
app.MapGet("/indicator-evidence/snapshot", () =>
{
    var path = Path.Combine(repo, ".playwright-mcp/indicator-evidence/snapshot.json");
    return File.Exists(path) ? Results.File(path, "application/json") : Results.NotFound();
});
app.MapGet("/chart-evidence/snapshot", () =>
{
    var path = Path.Combine(repo, ".playwright-mcp/real-chart-evidence/snapshot.json");
    return File.Exists(path) ? Results.File(path, "application/json") : Results.NotFound();
});
app.Use(async (context, next) =>
{
    if (context.Request.Path == "/") { context.Response.Redirect("/uygulama"); return; }
    await next();
});
app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(Path.Combine(repo, "src/Alpheon.Web/wwwroot")) });
#if DEBUG
const string buildConfiguration = "Debug";
#else
const string buildConfiguration = "Release";
#endif
app.MapGet("/Alpheon.Web.styles.css", () => Results.File(Path.Combine(repo,
    "src/Alpheon.Web/obj", buildConfiguration, "net10.0/scopedcss/bundle/Alpheon.Web.styles.css"), "text/css"));
// Direct DLL references omit the Web project's collocated JavaScript asset graph.
app.MapGet("/Components/MarketChart.razor.js", () => Results.File(
    Path.Combine(repo, "src/Alpheon.Web/Components/MarketChart.razor.js"), "text/javascript"));
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();
app.MapStaticAssets();
app.MapRazorComponents<PreviewApp>().AddInteractiveServerRenderMode()
    .AddAdditionalAssemblies(typeof(Alpheon.Web.Components.Pages.Dashboard).Assembly);
app.Run();

public sealed class PreviewKeyRepository : Microsoft.AspNetCore.DataProtection.Repositories.IXmlRepository
{
    private readonly object sync = new();
    private readonly List<System.Xml.Linq.XElement> elements = [];
    public IReadOnlyCollection<System.Xml.Linq.XElement> GetAllElements()
    {
        lock (sync) return elements.Select(x => new System.Xml.Linq.XElement(x)).ToArray();
    }
    public void StoreElement(System.Xml.Linq.XElement element, string friendlyName)
    {
        lock (sync) elements.Add(new System.Xml.Linq.XElement(element));
    }
}

public class FixtureProxy : DispatchProxy
{
    public Func<MethodInfo, object?[]?, object?> Handler { get; set; } = null!;
    public static T For<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = Create<T, FixtureProxy>();
        ((FixtureProxy)(object)proxy).Handler = handler;
        return proxy;
    }
    protected override object? Invoke(MethodInfo? method, object?[]? args) => Handler(method!, args);
}

public sealed class PreviewAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, "fixture"), new Claim(ClaimTypes.Name, "ornek@alpheon.local")],
            Scheme.Name);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
    }
}

public sealed class FixtureHistory(Guid id) : ITestnetExecutionService
{
    public Task<IReadOnlyList<TestnetExecutionSummary>> ListAsync(Guid workspaceId, string userId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<TestnetExecutionSummary>>([new(id, DeploymentState.Paused, 12, 3, 6, 2, 4, 0m, null, null)]);
    public Task<TestnetOrderHistoryPage> OrdersAsync(Guid workspaceId, string userId, Guid deploymentId, int page = 1, CancellationToken cancellationToken = default)
    {
        var states = Enum.GetValues<TestnetOrderState>();
        var rows = Enumerable.Range(1, 12).Select(n => new TestnetOrderHistoryItem(Guid.NewGuid(), n == 1 ? "UZUNCOINSEMBOLUTRY" : "BTCTRY",
            n % 2 == 0 ? "CLOSE" : "ENTRY", n % 2 == 0 ? "SELL" : "BUY", 0.125m, n % 3 == 0 ? null : 0.05m,
            n % 3 == 0 ? null : 1234567.12345678m, "TRY", states[(n - 1) % states.Length],
            n % 2 == 0 ? "exchange_result_mismatch" : "exchange_timeout", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(1), null, false))
            .Skip((page - 1) * 10).Take(10).ToList();
        return Task.FromResult(new TestnetOrderHistoryPage(rows, 12, page, 10));
    }
}

public sealed class FixtureReconciliation : ITestnetReconciliationService
{
    public Task<TestnetRecheckResult> RecheckAsync(Guid workspaceId, string userId, Guid intentId, CancellationToken cancellationToken = default) =>
        Task.FromException<TestnetRecheckResult>(new InvalidOperationException("Önizlemede borsa mutabakatı çalıştırılamaz."));

    public Task<TestnetResidualCloseResult> QueueResidualCloseAsync(Guid workspaceId, string userId, Guid intentId, CancellationToken cancellationToken = default) =>
        Task.FromException<TestnetResidualCloseResult>(new InvalidOperationException("Önizlemede kapatma emri oluşturulamaz."));

    public Task ResumeAsync(Guid workspaceId, string userId, Guid deploymentId, CancellationToken cancellationToken = default) =>
        Task.FromException(new InvalidOperationException("Önizlemede testnet motoru devam ettirilemez."));
}

public sealed class FixtureAccountCheckpoints : ITestnetAccountCheckpointService
{
    public Task<TestnetAccountCheckpointSummary> CaptureBaselineAsync(Guid workspaceId, string userId, Guid deploymentId, CancellationToken cancellationToken = default) =>
        Task.FromException<TestnetAccountCheckpointSummary>(new InvalidOperationException("Önizlemede hesap bakiyesi doğrulanamaz."));

    public Task<TestnetAccountCheckpointSummary> RecheckAsync(Guid workspaceId, string userId, Guid deploymentId, CancellationToken cancellationToken = default) =>
        Task.FromException<TestnetAccountCheckpointSummary>(new InvalidOperationException("Önizlemede hesap bakiyesi yeniden doğrulanamaz."));
}
