param(
    [int]$Port = 17325,
    [int]$WaitExitSeconds = 15,
    [int]$SteamSyncWaitSeconds = 5
)

$ErrorActionPreference = 'Stop'
$mcpUrl = "http://127.0.0.1:$Port/mcp"

$procs = @(Get-Process -Name 'Probably Stolen*' -ErrorAction SilentlyContinue)
if ($procs.Count -eq 0) {
    Write-Output "Probably Stolen is not running."
    exit 0
}

# 1. Request graceful Unity Application.Quit() via MCP (does NOT overwrite player saves)
$quitSent = $false
try {
    $quitBody = '{"jsonrpc":"2.0","id":999,"method":"tools/call","params":{"name":"ps_quit_game","arguments":{}}}'
    $resp = Invoke-RestMethod -Uri $mcpUrl -Method Post -ContentType 'application/json' -Body $quitBody -TimeoutSec 2
    if ($resp -and $resp.result -and -not $resp.result.isError) {
        $quitSent = $true
    }
} catch {}

if (-not $quitSent) {
    foreach ($p in $procs) {
        try { $null = $p.CloseMainWindow() } catch {}
    }
}

$deadline = (Get-Date).AddSeconds($WaitExitSeconds)
while ((Get-Date) -lt $deadline) {
    $alive = @(Get-Process -Name 'Probably Stolen*' -ErrorAction SilentlyContinue)
    if ($alive.Count -eq 0) { break }
    Start-Sleep -Milliseconds 400
}

$stillAlive = @(Get-Process -Name 'Probably Stolen*' -ErrorAction SilentlyContinue)
if ($stillAlive.Count -gt 0) {
    Write-Output "Process did not exit gracefully within ${WaitExitSeconds}s; forcing stop..."
    $stillAlive | Stop-Process -Force
    Start-Sleep -Milliseconds 800
}

if ($SteamSyncWaitSeconds -gt 0) {
    Start-Sleep -Seconds $SteamSyncWaitSeconds
}

Write-Output ("Probably Stolen closed cleanly (via_mcp={0}, steam_sync_wait={1}s)." -f $quitSent, $SteamSyncWaitSeconds)
