param(
    [string]$TaskName = "AlpheonPaper",
    [string]$Database = "trade_state.db"
)

$ErrorActionPreference = "Stop"
$AlpheonRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$Runner = Join-Path $AlpheonRoot "run_alpheon.ps1"
$PowerShell = (Get-Command pwsh -ErrorAction Stop).Source
$Arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$Runner`" -Database `"$Database`""
$Action = New-ScheduledTaskAction -Execute $PowerShell -Argument $Arguments -WorkingDirectory $AlpheonRoot
$Trigger = New-ScheduledTaskTrigger -AtLogOn -User $env:USERNAME
$Settings = New-ScheduledTaskSettingsSet -RestartCount 20 -RestartInterval (New-TimeSpan -Minutes 1) -ExecutionTimeLimit ([TimeSpan]::Zero)
$Principal = New-ScheduledTaskPrincipal -UserId $env:USERNAME -LogonType Interactive -RunLevel Limited

Register-ScheduledTask -TaskName $TaskName -Action $Action -Trigger $Trigger -Settings $Settings -Principal $Principal -Force | Out-Null
Write-Host "Zamanlanmış görev kuruldu: $TaskName"
Write-Host "Başlatmak için: Start-ScheduledTask -TaskName '$TaskName'"

