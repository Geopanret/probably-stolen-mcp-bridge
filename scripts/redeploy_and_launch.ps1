param(
    [string]$Version = '0.1.0',
    [string]$GameDir = '',
    [int]$Port = 17325,
    [int]$WaitHealthTimeoutSeconds = 45,
    [switch]$SkipBuild,
    [switch]$LaunchOnly
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Resolve-GameDir.ps1')
$GameDir = Resolve-ProbablyStolenGameDir -ExplicitGameDir $GameDir

$projectRoot = Split-Path -Parent $PSScriptRoot
$healthUrl = "http://127.0.0.1:$Port/health"
$mcpUrl = "http://127.0.0.1:$Port/mcp"

if (-not $SkipBuild -and -not $LaunchOnly) {
    Write-Output "=== [1/5] Building Mod v$Version ==="
    & (Join-Path $projectRoot 'build.ps1') -Version $Version -GameDir $GameDir
}

Write-Output "=== [2/5] Gracefully closing running Probably Stolen (if any) ==="
$procs = @(Get-Process -Name 'Probably Stolen*' -ErrorAction SilentlyContinue)
if ($procs.Count -gt 0) {
    # Try graceful MCP ps_quit_game first if server is up
    try {
        $quitBody = '{"jsonrpc":"2.0","id":999,"method":"tools/call","params":{"name":"ps_quit_game","arguments":{}}}'
        $null = Invoke-RestMethod -Uri $mcpUrl -Method Post -ContentType 'application/json' -Body $quitBody -TimeoutSec 2
    } catch {
        # Fallback to graceful WM_CLOSE
        foreach ($p in $procs) {
            try { $null = $p.CloseMainWindow() } catch {}
        }
    }

    $deadline = (Get-Date).AddSeconds(15)
    while ((Get-Date) -lt $deadline) {
        $alive = @(Get-Process -Name 'Probably Stolen*' -ErrorAction SilentlyContinue)
        if ($alive.Count -eq 0) { break }
        Start-Sleep -Milliseconds 400
    }

    $stillAlive = @(Get-Process -Name 'Probably Stolen*' -ErrorAction SilentlyContinue)
    if ($stillAlive.Count -gt 0) {
        Write-Output "Process did not exit gracefully within 15s; stopping process..."
        $stillAlive | Stop-Process -Force
        Start-Sleep -Milliseconds 800
    }
}

if (-not $LaunchOnly) {
    Write-Output "=== [3/5] Deploying v$Version to Mods\ps_mcp_bridge ==="
    & (Join-Path $projectRoot 'deploy.ps1') -Version $Version -GameDir $GameDir
} else {
    Write-Output "=== [3/5] LaunchOnly set — skipping deploy ==="
}

Write-Output "=== [4/5] Launching Probably Stolen ==="
$exePath = Join-Path $GameDir 'Probably Stolen.exe'
if (-not (Test-Path -LiteralPath $exePath)) {
    throw "Game executable not found: $exePath"
}
Start-Process -FilePath $exePath -WorkingDirectory $GameDir

Write-Output "=== [5/5] Waiting for MCP server at $healthUrl (timeout ${WaitHealthTimeoutSeconds}s) ==="
$waitDeadline = (Get-Date).AddSeconds($WaitHealthTimeoutSeconds)
$ready = $false
while ((Get-Date) -lt $waitDeadline) {
    try {
        $h = Invoke-RestMethod -Uri $healthUrl -Method Get -TimeoutSec 2
        if ($h.ok -eq $true) {
            Write-Output ("MCP SERVER READY: " + ($h | ConvertTo-Json -Compress))
            $ready = $true
            break
        }
    } catch {}
    Start-Sleep -Milliseconds 1000
}

if (-not $ready) {
    throw "Timed out waiting for MCP server at $healthUrl after ${WaitHealthTimeoutSeconds}s."
}
