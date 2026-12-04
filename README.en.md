# Alpheon

> **Language:** English | [Türkçe](README.md)

**Alpheon** is a full-stack (.NET + Python) quantitative strategy workbench for **versioned crypto strategy design, deterministic historical backtesting, walk-forward/holdout stress validation, and isolated paper trading** across active Binance Spot and USDⓈ-M Perpetual markets.

> **Safety Notice:** Alpheon does **not** send live real-money orders. Order execution is restricted to isolated paper trading and strictly gated Binance Spot / USDⓈ-M Futures **Testnet** verification. Historical backtest and paper results are not a guarantee of future performance.

## Key Features

- **Multi-Quote Binance Catalog (Not Limited to USDT):** Search and select active Spot or Perpetual instruments across supported base assets (`BTC`, `ETH`, `SOL`, etc.) and quote/settlement assets (`TRY`, `USDC`, `FDUSD`, `BTC`, `ETH`, `USDT`). Each strategy version captures an immutable catalog snapshot and benchmark.
- **Versioned Strategy Lab:** Define and compare immutable strategy versions across controlled risk, universe, signal, exit, liquidity, and cost parameters, with side-by-side comparison and signal audit timelines explaining every entry, skip, and exit.
- **Fail-Closed Backtesting & Stress Suite:** Deterministic backtests with accounting reconciliation (fees, funding, spread/slippage), four-window walk-forward evaluation, and out-of-sample holdout stress testing under elevated costs and partial-fill delays.
- **Isolated Paper Trading Engine:** Runs version-locked paper deployments with workspace-scoped HMAC internal API keys, heartbeat monitoring, and interactive candlestick/position visualization.
- **Gated Testnet Verification:** Requires passing backtest gates, long-running paper trading evidence, 2FA, and balance/fill reconciliation with SHA-256 integrity hashes before forwarding paper trades to Binance Testnet.
- **Auditable Evidence Reports:** Exportable JSON/CSV trade, equity, and signal ledgers with SHA-256 manifests and verifiable summary PDF reports.
- **Workspace & Operational Controls:** Role-based workspace access (`Owner`, `Admin`, `Viewer`), activity audit logs, and `/health/live` & `/health/ready` operational probes.

## Tech Stack

- **Web & Application Layer:** .NET / ASP.NET Core Blazor (`src/Alpheon.Web`, `src/Alpheon.Application`, `src/Alpheon.Infrastructure`, `src/Alpheon.Domain`)
- **Quant & Paper Engine:** Python (`alpheon_core.py`, `TradeBot.py`, `StrategyCompare.py`, `PaperReplay.py`, `dashboard.py`)
- **Testing:** `pytest` (Python) and `xUnit` / SQL & Playwright E2E suites (`tests/`, `tests-dotnet/`, `tools/`)

## Getting Started

### Prerequisites

- Python 3.11+
- .NET SDK (matching `Alpheon.slnx`)
- SQL Server (for local web app development)

### Install Python Dependencies

```powershell
python -m pip install requests pandas numpy websocket-client
```

### Local Configuration

Configure your local connection string, SMTP, or sandbox settings via `dotnet user-secrets`, environment variables, or a local untracked `src/Alpheon.Web/appsettings.Development.json` (ignored by `.gitignore`). See [`src/Alpheon.Web/appsettings.json`](src/Alpheon.Web/appsettings.json) for the configuration schema.

### Run Tests

```powershell
python -m pytest -q
dotnet test .\tests-dotnet\Alpheon.Tests\Alpheon.Tests.csproj --no-restore
```

### Historical Backtest & Strategy Comparison CLI

Compare candidate and control profiles on identical historical data slices:

```powershell
python .\StrategyCompare.py --days 1095 --output-dir .\reports\strategy_comparison
```

Run a single timeframe or multi-timeframe selection suite:

```powershell
python TradeBot.py --days 1095 --timeframe 1h --regime-timeframe 4h
python TradeBot.py --days 1095 --select-timeframes 1h,4h
```

## License

This project is licensed under the [MIT License](LICENSE).
