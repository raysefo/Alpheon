param(
    [string]$Database = "trade_state.db",
    [string]$LogFile = "paper_bot.log",
    [int]$DashboardPort = 8765,
    [int]$RestartDelaySeconds = 15,
    [string]$InternalApiKey = $env:ALPHEON_INTERNAL_API_KEY
)

$ErrorActionPreference = "Stop"
$AlpheonRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$DatabasePath = [IO.Path]::GetFullPath((Join-Path $AlpheonRoot $Database))
$LogPath = [IO.Path]::GetFullPath((Join-Path $AlpheonRoot $LogFile))
$Python = (Get-Command python -ErrorAction Stop).Source

if ([string]::IsNullOrWhiteSpace($InternalApiKey) -or $InternalApiKey.Length -lt 24) {
    throw "ALPHEON_INTERNAL_API_KEY en az 24 karakter olarak tanımlanmalıdır."
}
$env:ALPHEON_INTERNAL_API_KEY = $InternalApiKey

$DashboardScript = Join-Path $AlpheonRoot "dashboard.py"
$DashboardArgs = "`"$DashboardScript`" --db `"$DatabasePath`" --log `"$LogPath`" --port $DashboardPort --supervise --restart-delay $RestartDelaySeconds"
$Dashboard = Start-Process -FilePath $Python -ArgumentList $DashboardArgs -WorkingDirectory $AlpheonRoot -WindowStyle Hidden -PassThru

try {
    Wait-Process -Id $Dashboard.Id
}
finally {
    if ($Dashboard -and -not $Dashboard.HasExited) {
        Stop-Process -Id $Dashboard.Id -ErrorAction SilentlyContinue
    }
}
