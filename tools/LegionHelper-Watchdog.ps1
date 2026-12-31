# Legion Helper watchdog: relaunches the elevated tray helper via its logon task if it ever exits.
# Installed as scheduled task "LegionHelperWatchdog" (every minute). Safe to run manually any time.
$ErrorActionPreference = 'SilentlyContinue'
$running = Get-Process -Name LegionHelper -ErrorAction SilentlyContinue
if (-not $running) {
    & schtasks.exe /run /tn "LegionHelper" | Out-Null
}
