param(
    [int]$GamePid = 0,
    [int]$Port = 17325,
    [int]$IdleMinutes = 10,
    [int]$PollIntervalSeconds = 30
)

$ErrorActionPreference = 'SilentlyContinue'
if ($IdleMinutes -le 0) { exit 0 }

$healthUrl = "http://127.0.0.1:$Port/health"
$thresholdSeconds = $IdleMinutes * 60
$stopScript = Join-Path $PSScriptRoot 'Stop-GameSafe.ps1'

while ($true) {
    Start-Sleep -Seconds $PollIntervalSeconds

    # Only guard the specific background-launched game instance; exit immediately if user closed or replaced it
    if ($GamePid -gt 0) {
        $proc = Get-Process -Id $GamePid -ErrorAction SilentlyContinue
        if (-not $proc) { exit 0 }
    } else {
        $procs = @(Get-Process -Name 'Probably Stolen*' -ErrorAction SilentlyContinue)
        if ($procs.Count -eq 0) { exit 0 }
    }

    try {
        $h = Invoke-RestMethod -Uri $healthUrl -Method Get -TimeoutSec 2
        if ($h -and $h.ok -eq $true -and $null -ne $h.idle_seconds) {
            if ([double]$h.idle_seconds -ge $thresholdSeconds) {
                & $stopScript -Port $Port -SteamSyncWaitSeconds 3 | Out-Null
                exit 0
            }
        }
    } catch {
        # If MCP server is unreachable, check if game process is still alive on next tick
    }
}
