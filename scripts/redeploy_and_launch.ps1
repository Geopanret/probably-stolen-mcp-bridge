param(
    [string]$Version = '0.1.1',
    [string]$GameDir = '',
    [int]$Port = 17325,
    [int]$WaitHealthTimeoutSeconds = 90,
    [int]$SteamSyncWaitSeconds = 5,
    [int]$IdleAutoQuitMinutes = 10,
    [switch]$SkipBuild,
    [switch]$LaunchOnly,
    [switch]$Foreground,
    [switch]$SkipBackup,
    [switch]$DisableSteamCloudAutoConfirm
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Resolve-GameDir.ps1')
$GameDir = Resolve-ProbablyStolenGameDir -ExplicitGameDir $GameDir

$projectRoot = Split-Path -Parent $PSScriptRoot
$healthUrl = "http://127.0.0.1:$Port/health"
$mcpUrl = "http://127.0.0.1:$Port/mcp"

# Lightweight Win32 helper for non-intrusive background launch (HWND_BOTTOM + restore focus)
if (-not ('PsMcpWin32' -as [type])) {
    Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;

public static class PsMcpWin32
{
    public static readonly IntPtr HWND_BOTTOM = new IntPtr(1);
    public const uint SWP_NOSIZE = 0x0001;
    public const uint SWP_NOMOVE = 0x0002;
    public const uint SWP_NOACTIVATE = 0x0010;

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
}
"@
}

$uiaReady = $false
if (-not $DisableSteamCloudAutoConfirm) {
    try {
        Add-Type -AssemblyName UIAutomationClient -ErrorAction Stop
        Add-Type -AssemblyName UIAutomationTypes -ErrorAction Stop
        $uiaReady = $true
    } catch {
        Write-Output "WARN: UIAutomation assemblies unavailable; Steam Cloud dialog auto-confirm disabled."
    }
}

function Try-ConfirmSteamCloudDialog {
    param([bool]$BackupVerified)
    if (-not $uiaReady -or -not $BackupVerified) { return $false }

    try {
        $root = [System.Windows.Automation.AutomationElement]::RootElement
        $winCond = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::Window
        )
        $windows = $root.FindAll([System.Windows.Automation.TreeScope]::Children, $winCond)
        if ($null -eq $windows) { return $false }

        $steamPids = @{}
        foreach ($sp in @(Get-Process -Name 'steam', 'steamwebhelper' -ErrorAction SilentlyContinue)) {
            $steamPids[$sp.Id] = $true
        }
        if ($steamPids.Count -eq 0) { return $false }

        foreach ($w in $windows) {
            $procId = $w.Current.ProcessId
            if (-not $steamPids.ContainsKey($procId)) { continue }

            $winName = [string]$w.Current.Name
            # Gather all text inside this Steam window to confirm it is specifically a Cloud Sync launch dialog
            $textCond = New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                [System.Windows.Automation.ControlType]::Text
            )
            $texts = $w.FindAll([System.Windows.Automation.TreeScope]::Descendants, $textCond)
            $combined = $winName
            if ($null -ne $texts) {
                foreach ($t in $texts) { $combined += ' ' + [string]$t.Current.Name }
            }

            $isCloudDialog = ($combined -match 'Cloud|云存档|云同步|尚未同步|未同步|out of sync|unable to sync|无法同步')
            if (-not $isCloudDialog) { continue }

            # Find a safe Play Anyway / Continue / OK button via UIA InvokePattern (never moves physical cursor)
            $btnCond = New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                [System.Windows.Automation.ControlType]::Button
            )
            $buttons = $w.FindAll([System.Windows.Automation.TreeScope]::Descendants, $btnCond)
            if ($null -eq $buttons) { continue }

            foreach ($b in $buttons) {
                $bName = ([string]$b.Current.Name).Trim()
                if ($bName -match '^(Play Anyway|Launch Anyway|Continue|OK|仍然运行|仍然启动|仍然开始|继续|确定)$') {
                    $invokePattern = $null
                    if ($b.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$invokePattern)) {
                        $invokePattern.Invoke()
                        Write-Output "STEAM CLOUD DIALOG AUTO-CONFIRMED (backup verified): Window='$winName', Button='$bName'"
                        return $true
                    }
                }
            }
        }
    } catch {
        # Ignore transient UIA tree errors while Steam is redrawing
    }
    return $false
}

# === [0/6] Mandatory Pre-Launch Local Save Auto-Backup ===
$backupVerified = $false
if (-not $SkipBackup) {
    Write-Output "=== [0/6] Backing up local saves before restart (Backup-Saves.ps1) ==="
    $backupResult = & (Join-Path $PSScriptRoot 'Backup-Saves.ps1')
    if (-not $backupResult -or -not $backupResult.Ok) {
        throw "Mandatory pre-launch save backup failed! Aborting launch to protect player saves."
    }
    $backupVerified = $true
    if ($backupResult.SkippedUnchanged) {
        Write-Output ("Save backup verified (unchanged since last snapshot, 0 bytes written) -> {0}" -f $backupResult.BackupDir)
    } else {
        Write-Output ("Save backup verified: {0} files ({1} MB) -> {2}" -f $backupResult.FileCount, $backupResult.TotalMB, $backupResult.BackupDir)
    }
} else {
    Write-Output "=== [0/6] SkipBackup set — save backup skipped (Steam Cloud auto-confirm disabled for safety) ==="
}

if (-not $SkipBuild -and -not $LaunchOnly) {
    Write-Output "=== [1/6] Building Mod v$Version ==="
    & (Join-Path $projectRoot 'build.ps1') -Version $Version -GameDir $GameDir
}

Write-Output "=== [2/6] Gracefully closing running Probably Stolen (if any) ==="
$hadRunningProcess = $false
$procs = @(Get-Process -Name 'Probably Stolen*' -ErrorAction SilentlyContinue)
if ($procs.Count -gt 0) {
    $hadRunningProcess = $true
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
    Write-Output "=== [3/6] Deploying v$Version to Mods\ps_mcp_bridge ==="
    & (Join-Path $projectRoot 'deploy.ps1') -Version $Version -GameDir $GameDir
} else {
    Write-Output "=== [3/6] LaunchOnly set — skipping deploy ==="
}

# Cooldown so Steam Cloud finishes uploading saves before relaunching
if ($hadRunningProcess -and $SteamSyncWaitSeconds -gt 0) {
    Write-Output "=== [4/6] Waiting ${SteamSyncWaitSeconds}s for Steam Cloud sync settle ==="
    Start-Sleep -Seconds $SteamSyncWaitSeconds
}

Write-Output ("=== [5/6] Launching Probably Stolen (mode={0}) ===" -f ($(if ($Foreground) { 'Foreground' } else { 'Background/Silent' })))
$exePath = Join-Path $GameDir 'Probably Stolen.exe'
if (-not (Test-Path -LiteralPath $exePath)) {
    throw "Game executable not found: $exePath"
}

$prevForeground = [PsMcpWin32]::GetForegroundWindow()
# Launch with ZERO custom CLI arguments so Steam's SteamAPI.RestartAppIfNecessary
# never triggers the "Launch game with custom arguments" confirmation prompt.
$launchedProc = Start-Process -FilePath $exePath -WorkingDirectory $GameDir -PassThru

Write-Output "=== [6/6] Waiting for MCP server at $healthUrl (timeout ${WaitHealthTimeoutSeconds}s) ==="
$waitDeadline = (Get-Date).AddSeconds($WaitHealthTimeoutSeconds)
$ready = $false
$pushedBehindCount = 0
$steamConfirmed = $false

while ((Get-Date) -lt $waitDeadline) {
    # Keep game window behind user's foreground window during startup without minimizing it
    if (-not $Foreground -and $pushedBehindCount -lt 10) {
        try {
            $gp = Get-Process -Name 'Probably Stolen*' -ErrorAction SilentlyContinue | Select-Object -First 1
            if ($gp -and $gp.MainWindowHandle -ne [IntPtr]::Zero) {
                $null = [PsMcpWin32]::SetWindowPos(
                    $gp.MainWindowHandle,
                    [PsMcpWin32]::HWND_BOTTOM,
                    0, 0, 0, 0,
                    ([PsMcpWin32]::SWP_NOMOVE -bor [PsMcpWin32]::SWP_NOSIZE -bor [PsMcpWin32]::SWP_NOACTIVATE)
                )
                if ($prevForeground -ne [IntPtr]::Zero -and $prevForeground -ne $gp.MainWindowHandle) {
                    $null = [PsMcpWin32]::SetForegroundWindow($prevForeground)
                }
                $pushedBehindCount++
            }
        } catch {}
    }

    # If Steam blocks launch with Cloud Sync Out-of-Sync dialog, auto-confirm ONLY if local save backup succeeded
    if (-not $steamConfirmed -and $backupVerified -and -not $DisableSteamCloudAutoConfirm) {
        if (Try-ConfirmSteamCloudDialog -BackupVerified $backupVerified) {
            $steamConfirmed = $true
        }
    }

    try {
        $h = Invoke-RestMethod -Uri $healthUrl -Method Get -TimeoutSec 2
        if ($h.ok -eq $true) {
            Write-Output ("MCP SERVER READY: " + ($h | ConvertTo-Json -Compress))
            $ready = $true
            break
        }
    } catch {}

    Start-Sleep -Milliseconds ($(if ($pushedBehindCount -lt 3) { 300 } else { 1000 }))
}

if (-not $ready) {
    throw "Timed out waiting for MCP server at $healthUrl after ${WaitHealthTimeoutSeconds}s."
}

# Start detached idle watchdog ONLY for silent background automation sessions (never affects manual launches)
if (-not $Foreground -and $IdleAutoQuitMinutes -gt 0) {
    $liveGame = Get-Process -Name 'Probably Stolen*' -ErrorAction SilentlyContinue | Select-Object -First 1
    $watchScript = Join-Path $PSScriptRoot 'Watch-IdleQuit.ps1'
    if ($liveGame -and (Test-Path -LiteralPath $watchScript)) {
        Start-Process -FilePath 'powershell.exe' -WindowStyle Hidden -ArgumentList @(
            '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $watchScript,
            '-GamePid', $liveGame.Id,
            '-Port', $Port,
            '-IdleMinutes', $IdleAutoQuitMinutes
        ) | Out-Null
        Write-Output ("Idle auto-quit watchdog started (PID={0}, timeout={1} min without MCP activity)." -f $liveGame.Id, $IdleAutoQuitMinutes)
    }
}
