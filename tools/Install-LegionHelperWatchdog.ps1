<#
.SYNOPSIS
  One-time elevated installer for the Legion Helper watchdog task.
  Run from an elevated PowerShell prompt (the app's tray "Run on startup" tick is separate).

.DESCRIPTION
  Copies LegionHelper-Watchdog.ps1 next to itself under %LOCALAPPDATA%\LegionHelper and
  creates the "LegionHelperWatchdog" scheduled task: every 5 minutes, highest available,
  hidden; it relaunches the elevated LegionHelper tray instance (via the existing
  "LegionHelper" logon task) whenever the helper is not running. This makes the helper
  behave like a service: no quit path in the UI, auto-restart if it ever dies.
  To remove: schtasks /Delete /TN LegionHelperWatchdog /F  (as administrator).
#>
$ErrorActionPreference = 'Stop'

$src = @('LegionHelper-Watchdog.ps1', 'Watchdog.ps1') | ForEach-Object { Join-Path $PSScriptRoot $_ } | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $src) { throw "Watchdog script not found next to installer (expected LegionHelper-Watchdog.ps1)." }
$dstDir = Join-Path $env:LOCALAPPDATA 'LegionHelper'
New-Item -ItemType Directory -Force -Path $dstDir | Out-Null
$dst = Join-Path $dstDir 'Watchdog.ps1'
Copy-Item $src $dst -Force
Write-Host "Watchdog copied to $dst"

$action = "powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$dst`""
& schtasks.exe /Create /F /TN LegionHelperWatchdog /SC MINUTE /MO 5 /RL HIGHEST /TR $action
if ($LASTEXITCODE -ne 0) { throw "schtasks /Create failed with exit code $LASTEXITCODE" }

& schtasks.exe /Run /TN LegionHelperWatchdog
Write-Host "Watchdog installed and triggered once. It checks every 5 minutes and relaunches LegionHelper via its logon task if missing."
