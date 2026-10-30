using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Alpheon.Application;
using Alpheon.Domain;
using Alpheon.Infrastructure.Engine;
using Alpheon.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.DependencyInjection;

namespace Alpheon.Infrastructure.Services;

public sealed class BacktestJobWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<PythonEngineOptions> options,
    IHostEnvironment environment,
    ILogger<BacktestJobWorker> logger) : BackgroundService
{
    private readonly PythonEngineOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var backoff = new WorkerFailureBackoff(TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(1));
        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = TimeSpan.FromSeconds(5);
            try
            {
                var claimed = await ClaimAsync(stoppingToken);
                if (claimed is not null) await RunAsync(claimed.Value.Run, claimed.Value.ConfigJson, stoppingToken);
                backoff.Success();
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception)
            {
                var retry = backoff.Failure();
                delay = retry.Delay;
                if (retry.IncludeException)
                    logger.LogError(exception, "Backtest worker çevrimi başarısız oldu; {RetryDelaySeconds} saniye sonra yeniden denenecek.", retry.Delay.TotalSeconds);
                else
                    logger.LogWarning("Backtest worker hatası sürüyor. Hata={ErrorType}, Ardışık={FailureCount}, Bekleme={RetryDelaySeconds}s",
                        exception.GetType().Name, retry.ConsecutiveFailures, retry.Delay.TotalSeconds);
            }
            await Task.Delay(delay, stoppingToken);
        }
    }

    private async Task<(BacktestRun Run, string ConfigJson)?> ClaimAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var dbFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var executionStrategy = db.Database.CreateExecutionStrategy();
        return await executionStrategy.ExecuteAsync<(BacktestRun Run, string ConfigJson)?>(async () =>
        {
            await using var claimDb = await dbFactory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await claimDb.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellationToken);
            var run = await claimDb.BacktestRuns.IgnoreQueryFilters().Where(x => x.State == BacktestState.Queued)
                .OrderBy(x => x.QueuedAt).FirstOrDefaultAsync(cancellationToken);
            if (run is null) return null;
            var config = await claimDb.StrategyVersions.IgnoreQueryFilters().Where(x => x.Id == run.StrategyVersionId && x.WorkspaceId == run.WorkspaceId)
                .Select(x => x.CanonicalConfigJson).SingleAsync(cancellationToken);
            run.State = BacktestState.Running;
            run.StartedAt = DateTimeOffset.UtcNow;
            run.WorkerId = $"{Environment.MachineName}:{Environment.ProcessId}";
            claimDb.AuditLogs.Add(AuditWriter.CreateEntry(run.WorkspaceId, run.RequestedByUserId,
                "backtest.started", $"backtest:{run.Id:N}", new
                {
                    result = "started",
                    run.StrategyVersionId,
                    run.EngineVersion,
                    run.HoldoutPolicyVersion
                }));
            await claimDb.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return (run, config);
        });
    }

    private async Task RunAsync(BacktestRun run, string configJson, CancellationToken cancellationToken)
    {
        var root = ResolveArtifactsRoot();
        var jobDirectory = Path.Combine(root, run.WorkspaceId.ToString("N"), run.Id.ToString("N"));
        Directory.CreateDirectory(jobDirectory);
        var configPath = Path.Combine(jobDirectory, "config.json");
        await File.WriteAllTextAsync(configPath, configJson, cancellationToken);
        var scriptPath = ResolveScriptPath();
        var startInfo = new ProcessStartInfo
        {
            FileName = _options.PythonExecutable,
            WorkingDirectory = Path.GetDirectoryName(scriptPath)!,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add(scriptPath);
        startInfo.ArgumentList.Add("--config"); startInfo.ArgumentList.Add(configPath);
        startInfo.ArgumentList.Add("--start"); startInfo.ArgumentList.Add(run.StartAt.UtcDateTime.ToString("yyyy-MM-dd"));
        startInfo.ArgumentList.Add("--end"); startInfo.ArgumentList.Add(run.EndAt.UtcDateTime.ToString("yyyy-MM-dd"));
        startInfo.ArgumentList.Add("--seed"); startInfo.ArgumentList.Add(run.RandomSeed.ToString(System.Globalization.CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("--output-dir"); startInfo.ArgumentList.Add(jobDirectory);
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Backtest Python süreci başlatılamadı.");
        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(Math.Clamp(_options.BacktestTimeoutMinutes, 1, 240)));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            if (cancellationToken.IsCancellationRequested) throw;
            await FailAsync(run, "timeout", cancellationToken);
            return;
        }
        var stdout = await stdoutTask;
        var stderr = await stderrTask;
        if (process.ExitCode != 0)
        {
            logger.LogWarning("Backtest işi başarısız. RunId: {RunId}, ExitCode: {ExitCode}, Detail: {Detail}", run.Id, process.ExitCode, Limit(stderr, 500));
            await FailAsync(run, ReadFailureCode(jobDirectory) ?? $"exit_{process.ExitCode}", cancellationToken);
            return;
        }
        var resultPath = Path.Combine(jobDirectory, "result.json");
        if (!File.Exists(resultPath)) { await FailAsync(run, "missing_result", cancellationToken); return; }
        var info = new FileInfo(resultPath);
        if (info.Length > 10 * 1024 * 1024) { await FailAsync(run, "result_too_large", cancellationToken); return; }
        BacktestResultContract contract;
        try
        {
            contract = ParseResultContract(await File.ReadAllTextAsync(resultPath, cancellationToken), run.EngineVersion, run.RandomSeed);
        }
        catch (BacktestResultContractException exception)
        {
            await FailAsync(run, exception.Code, cancellationToken);
            return;
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException or KeyNotFoundException or InvalidOperationException)
        {
            await FailAsync(run, "invalid_result_contract", cancellationToken);
            return;
        }
        var dataHash = contract.DataHash;
        var tradeHash = contract.TradeHash;
        var signalHash = contract.SignalHash;
        var holdoutTradeHash = contract.HoldoutTradeHash;
        var holdoutSignalHash = contract.HoldoutSignalHash;
        var tradesPath = Path.Combine(jobDirectory, "trades.csv");
        var equityPath = Path.Combine(jobDirectory, "equity.csv");
        var signalsPath = Path.Combine(jobDirectory, "signals.csv");
        var holdoutTradesPath = Path.Combine(jobDirectory, "holdout-trades.csv");
        var holdoutEquityPath = Path.Combine(jobDirectory, "holdout-equity.csv");
        var holdoutSignalsPath = Path.Combine(jobDirectory, "holdout-signals.csv");
        if (!ValidateArtifact(tradesPath, tradeHash, 100 * 1024 * 1024) ||
            !ValidateArtifact(signalsPath, signalHash, 250 * 1024 * 1024) ||
            !File.Exists(equityPath) || new FileInfo(equityPath).Length > 100 * 1024 * 1024 ||
            !ValidateArtifact(holdoutTradesPath, holdoutTradeHash, 100 * 1024 * 1024) ||
            !ValidateArtifact(holdoutSignalsPath, holdoutSignalHash, 250 * 1024 * 1024) ||
            !File.Exists(holdoutEquityPath) || new FileInfo(holdoutEquityPath).Length > 100 * 1024 * 1024)
        {
            await FailAsync(run, "artifact_hash_mismatch", cancellationToken);
            return;
        }
        var manifest = JsonSerializer.Serialize(new
        {
            version = 2,
            job = run.Id,
            files = new[] { "result.json", "trades.csv", "equity.csv", "signals.csv", "holdout-trades.csv", "holdout-equity.csv", "holdout-signals.csv" },
            hashes = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["result.json"] = ArtifactHash(resultPath),
                ["trades.csv"] = tradeHash,
                ["equity.csv"] = ArtifactHash(equityPath),
                ["signals.csv"] = signalHash,
                ["holdout-trades.csv"] = holdoutTradeHash,
                ["holdout-equity.csv"] = ArtifactHash(holdoutEquityPath),
                ["holdout-signals.csv"] = holdoutSignalHash
            },
            workerOutput = Limit(stdout, 500)
        });
        await CompleteAsync(run, contract, manifest, cancellationToken);
    }

    internal async Task CompleteAsync(
        BacktestRun claimedRun,
        BacktestResultContract contract,
        string artifactManifestJson,
        CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        await using var strategyDb = await factory.CreateDbContextAsync(cancellationToken);
        await strategyDb.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var db = await factory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var completedAt = DateTimeOffset.UtcNow;
            var affected = await db.BacktestRuns.IgnoreQueryFilters()
                .Where(run => run.Id == claimedRun.Id && run.State == BacktestState.Running && run.WorkerId == claimedRun.WorkerId)
                .ExecuteUpdateAsync(update => update
                    .SetProperty(run => run.State, BacktestState.Succeeded)
                    .SetProperty(run => run.CompletedAt, completedAt)
                    .SetProperty(run => run.DataHash, contract.DataHash)
                    .SetProperty(run => run.TradeLedgerHash, contract.TradeHash)
                    .SetProperty(run => run.SignalLedgerHash, contract.SignalHash)
                    .SetProperty(run => run.MetricsJson, contract.MetricsJson)
                    .SetProperty(run => run.GateResultsJson, contract.GatesJson)
                    .SetProperty(run => run.ArtifactManifestJson, artifactManifestJson), cancellationToken);
            if (affected == 0)
            {
                await transaction.RollbackAsync(cancellationToken);
                return;
            }
            db.AuditLogs.Add(AuditWriter.CreateEntry(claimedRun.WorkspaceId, claimedRun.RequestedByUserId,
                "backtest.succeeded", $"backtest:{claimedRun.Id:N}", new
                {
                    result = "succeeded",
                    claimedRun.StrategyVersionId,
                    claimedRun.EngineVersion,
                    contract.DataHash,
                    trade_ledger_hash = contract.TradeHash,
                    signal_ledger_hash = contract.SignalHash
                }));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        });
    }

    internal async Task FailAsync(BacktestRun claimedRun, string code, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
        await using var strategyDb = await factory.CreateDbContextAsync(cancellationToken);
        await strategyDb.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var db = await factory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var failureCode = code.Length > 96 ? code[..96] : code;
            var completedAt = DateTimeOffset.UtcNow;
            var affected = await db.BacktestRuns.IgnoreQueryFilters()
                .Where(run => run.Id == claimedRun.Id && run.State == BacktestState.Running && run.WorkerId == claimedRun.WorkerId)
                .ExecuteUpdateAsync(update => update
                    .SetProperty(run => run.State, BacktestState.Failed)
                    .SetProperty(run => run.CompletedAt, completedAt)
                    .SetProperty(run => run.FailureCode, failureCode), cancellationToken);
            if (affected == 0)
            {
                await transaction.RollbackAsync(cancellationToken);
                return;
            }
            db.AuditLogs.Add(AuditWriter.CreateEntry(claimedRun.WorkspaceId, claimedRun.RequestedByUserId,
                "backtest.failed", $"backtest:{claimedRun.Id:N}", new
                {
                    result = "failed",
                    claimedRun.StrategyVersionId,
                    claimedRun.EngineVersion,
                    failure_code = failureCode
                }));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        });
    }

    private string ResolveScriptPath()
    {
        var path = Path.GetFullPath(Path.Combine(environment.ContentRootPath, _options.BacktestScriptPath));
        if (!File.Exists(path)) throw new FileNotFoundException("Backtest worker scripti bulunamadı.", path);
        return path;
    }
    private string ResolveArtifactsRoot()
    {
        var path = Path.GetFullPath(Path.Combine(environment.ContentRootPath, _options.BacktestArtifactsPath));
        Directory.CreateDirectory(path);
        return path;
    }
    private static string RequiredString(JsonElement root, string key)
    {
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Backtest sonuç nesnesi geçersiz.");
        var matches = root.EnumerateObject().Where(property => property.NameEquals(key)).Take(2).ToArray();
        return matches.Length == 1 && matches[0].Value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(matches[0].Value.GetString())
            ? matches[0].Value.GetString()!
            : throw new InvalidDataException($"Backtest sonucunda {key} eksik veya tekrarlı.");
    }
    private static string RequiredHash(JsonElement root, string key)
    {
        var value = RequiredString(root, key);
        return value.Length == 64 && value.All(character => char.IsAsciiHexDigit(character))
            ? value.ToLowerInvariant()
            : throw new InvalidDataException($"Backtest sonucunda {key} geçerli SHA-256 değil.");
    }
    internal static BacktestResultContract ParseResultContract(string json, string expectedEngineVersion, int expectedSeed)
    {
        using var result = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 64 });
        var root = result.RootElement;
        if (!StringFieldMatches(root, "engine_version", expectedEngineVersion))
            throw new BacktestResultContractException("engine_version_mismatch");
        if (!RandomSeedMatches(root, expectedSeed))
            throw new BacktestResultContractException("random_seed_mismatch");
        var dataHash = RequiredHash(root, "data_hash");
        var tradeHash = RequiredHash(root, "trade_ledger_hash");
        var signalHash = RequiredHash(root, "signal_ledger_hash");
        var holdoutTradeHash = RequiredHash(root, "holdout_trade_ledger_hash");
        var holdoutSignalHash = RequiredHash(root, "holdout_signal_ledger_hash");
        var metrics = RequiredObject(root, "metrics");
        var gates = RequiredObject(root, "gates");
        if (!HoldoutHashesMatch(metrics, holdoutTradeHash, holdoutSignalHash))
            throw new BacktestResultContractException("holdout_hash_mismatch");
        if (!EvidenceGatesMatch(metrics, gates))
            throw new BacktestResultContractException("invalid_result_contract");
        return new(dataHash, tradeHash, signalHash, holdoutTradeHash, holdoutSignalHash,
            metrics.GetRawText(), gates.GetRawText());
    }
    private static JsonElement RequiredObject(JsonElement root, string key)
    {
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Backtest sonuç nesnesi geçersiz.");
        var properties = root.EnumerateObject().Where(property => property.NameEquals(key)).Take(2).ToArray();
        return properties.Length == 1 && properties[0].Value.ValueKind == JsonValueKind.Object
            ? properties[0].Value
            : throw new InvalidDataException($"Backtest sonucunda {key} eksik, tekrarlı veya nesne değil.");
    }
    internal static bool ValidateArtifact(string path, string expectedHash, long maximumBytes)
    {
        if (!File.Exists(path)) return false;
        var info = new FileInfo(path);
        if (info.Length > maximumBytes) return false;
        using var stream = File.OpenRead(path);
        var actual = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        return CryptographicOperations.FixedTimeEquals(System.Text.Encoding.ASCII.GetBytes(actual), System.Text.Encoding.ASCII.GetBytes(expectedHash.ToLowerInvariant()));
    }
    internal static bool HoldoutHashesMatch(JsonElement metrics, string expectedTradeHash, string expectedSignalHash)
    {
        try
        {
            if (metrics.ValueKind != JsonValueKind.Object)
                return false;
            var holdoutProperties = metrics.EnumerateObject().Where(property => property.NameEquals("holdout")).Take(2).ToArray();
            if (holdoutProperties.Length != 1 || holdoutProperties[0].Value.ValueKind != JsonValueKind.Object)
                return false;
            var holdout = holdoutProperties[0].Value;
            return string.Equals(RequiredHash(holdout, "trade_ledger_hash"), expectedTradeHash, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(RequiredHash(holdout, "signal_ledger_hash"), expectedSignalHash, StringComparison.OrdinalIgnoreCase);
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }
    internal static bool EvidenceGatesMatch(JsonElement metrics, JsonElement gates)
    {
        try
        {
            if (metrics.ValueKind != JsonValueKind.Object || gates.ValueKind != JsonValueKind.Object ||
                !BacktestGatePolicy.HasCompleteContract(gates.GetRawText()) ||
                !PrimaryGatesMatch(metrics, gates))
                return false;
            return BacktestEvidenceAssessor.HasRequiredStressScenarioSet(metrics) &&
                   NestedGateCopiesMatch(metrics, gates, "walk_forward", "walk_forward_") &&
                   NestedGateCopiesMatch(metrics, gates, "holdout", "holdout_") &&
                   NestedGateCopiesMatch(metrics, gates, "stress", "stress_");
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }
    private static bool PrimaryGatesMatch(JsonElement metrics, JsonElement gates)
    {
        var profitFactor = FiniteNumber(metrics, "profit_factor");
        return GateEquals(gates, "minimum_150_trades", NonNegativeInteger(metrics, "trades") is >= 150) &&
               GateEquals(gates, "positive_net_pnl", FiniteNumber(metrics, "net_pnl") is > 0) &&
               GateEquals(gates, "positive_expectancy", FiniteNumber(metrics, "expectancy") is > 0) &&
               GateEquals(gates, "profit_factor_at_least_1_20", profitFactor is >= 1.20) &&
               GateEquals(gates, "max_drawdown_at_most_10_percent", FiniteNumber(metrics, "max_drawdown") is >= 0 and <= 0.10) &&
               GateEquals(gates, "accounting_error_at_most_0_01", FiniteNumber(metrics, "accounting_error") is double error && Math.Abs(error) <= 0.01) &&
               GateEquals(gates, "zero_risk_violations", NonNegativeInteger(metrics, "risk_limit_violations") == 0);
    }
    private static bool NestedGateCopiesMatch(JsonElement metrics, JsonElement gates, string sectionName, string prefix)
    {
        var sections = metrics.EnumerateObject().Where(property => property.NameEquals(sectionName)).Take(2).ToArray();
        if (sections.Length != 1 || sections[0].Value.ValueKind != JsonValueKind.Object)
            return false;
        var section = sections[0].Value;
        var nestedProperties = section.EnumerateObject().Where(property => property.NameEquals("gates")).Take(2).ToArray();
        var passedProperties = section.EnumerateObject().Where(property => property.NameEquals("passed")).Take(2).ToArray();
        if (nestedProperties.Length != 1 || nestedProperties[0].Value.ValueKind != JsonValueKind.Object ||
            passedProperties.Length != 1 || passedProperties[0].Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            return false;
        var nested = nestedProperties[0].Value;
        var expected = gates.EnumerateObject().Where(property => property.Name.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in nested.EnumerateObject())
        {
            if (!property.Name.StartsWith(prefix, StringComparison.Ordinal) || !seen.Add(property.Name) ||
                property.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                !GateEquals(gates, property.Name, property.Value.ValueKind == JsonValueKind.True))
                return false;
        }
        var allPassed = seen.Count > 0 && nested.EnumerateObject().All(property => property.Value.ValueKind == JsonValueKind.True);
        return seen.Count == expected.Length && expected.All(property => seen.Contains(property.Name)) &&
               (passedProperties[0].Value.ValueKind == JsonValueKind.True) == allPassed;
    }
    private static bool GateEquals(JsonElement gates, string name, bool expected)
    {
        var matches = gates.EnumerateObject().Where(property => property.NameEquals(name)).Take(2).ToArray();
        return matches.Length == 1 && matches[0].Value.ValueKind == (expected ? JsonValueKind.True : JsonValueKind.False);
    }
    private static double? FiniteNumber(JsonElement root, string name)
    {
        var matches = root.EnumerateObject().Where(property => property.NameEquals(name)).Take(2).ToArray();
        return matches.Length == 1 && matches[0].Value.ValueKind == JsonValueKind.Number &&
               matches[0].Value.TryGetDouble(out var value) && double.IsFinite(value) ? value : null;
    }
    private static int? NonNegativeInteger(JsonElement root, string name)
    {
        var matches = root.EnumerateObject().Where(property => property.NameEquals(name)).Take(2).ToArray();
        return matches.Length == 1 && matches[0].Value.ValueKind == JsonValueKind.Number &&
               matches[0].Value.TryGetInt32(out var value) && value >= 0 ? value : null;
    }
    internal static bool RandomSeedMatches(JsonElement result, int expectedSeed)
    {
        if (result.ValueKind != JsonValueKind.Object || expectedSeed < 1)
            return false;
        var properties = result.EnumerateObject().Where(property => property.NameEquals("random_seed")).Take(2).ToArray();
        return properties.Length == 1 && properties[0].Value.ValueKind == JsonValueKind.Number &&
               properties[0].Value.TryGetInt32(out var actual) && actual == expectedSeed;
    }
    internal static bool StringFieldMatches(JsonElement result, string field, string expected)
    {
        if (result.ValueKind != JsonValueKind.Object || string.IsNullOrWhiteSpace(field) || string.IsNullOrWhiteSpace(expected))
            return false;
        var properties = result.EnumerateObject().Where(property => property.NameEquals(field)).Take(2).ToArray();
        return properties.Length == 1 && properties[0].Value.ValueKind == JsonValueKind.String &&
               string.Equals(properties[0].Value.GetString(), expected, StringComparison.Ordinal);
    }
    internal static string ArtifactHash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
    private static string? ReadFailureCode(string directory)
    {
        var path = Path.Combine(directory, "failure.json");
        if (!File.Exists(path) || new FileInfo(path).Length > 64 * 1024) return null;
        try { using var document = JsonDocument.Parse(File.ReadAllText(path)); return document.RootElement.GetProperty("code").GetString(); }
        catch (Exception) { return null; }
    }
    private static string Limit(string value, int length) => value.Length <= length ? value : value[..length];

    internal sealed record BacktestResultContract(
        string DataHash,
        string TradeHash,
        string SignalHash,
        string HoldoutTradeHash,
        string HoldoutSignalHash,
        string MetricsJson,
        string GatesJson);

    internal sealed class BacktestResultContractException(string code) : Exception(code)
    {
        public string Code { get; } = code;
    }
}
