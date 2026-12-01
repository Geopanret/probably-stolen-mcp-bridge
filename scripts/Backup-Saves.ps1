param(
    [string]$SaveDir = '',
    [string]$BackupRoot = '',
    [int]$KeepCount = 15,
    [switch]$FullSaveBackup,
    [switch]$Force
)

$ErrorActionPreference = 'Stop'

if (-not $SaveDir) {
    $SaveDir = Join-Path $env:USERPROFILE 'AppData\LocalLow\Questing Goose Studio\Probably Stolen'
}
$SaveDir = $SaveDir.TrimEnd('\', '/')
if (-not (Test-Path -LiteralPath $SaveDir)) {
    throw "Probably Stolen save directory not found: $SaveDir"
}

$projectRoot = Split-Path -Parent $PSScriptRoot
if (-not $BackupRoot) {
    $BackupRoot = Join-Path $projectRoot '.save_backups'
}

# Collect candidate files first (metadata-only, zero disk writes)
$cutoff = (Get-Date).AddHours(-24)
$itemsToBackup = New-Object System.Collections.Generic.List[object]

$es3Files = @(Get-ChildItem -LiteralPath $SaveDir -Filter '*.es3' -File -ErrorAction SilentlyContinue)
foreach ($f in $es3Files) {
    $isCore = ($f.Name -eq 'SaveFile.es3') -or ($f.Name -eq 'saves_index.es3') -or ($f.Name -match '^save_\d+\.es3$')
    $isRecent = $f.LastWriteTime -ge $cutoff
    if ($FullSaveBackup -or $isCore -or $isRecent) {
        $itemsToBackup.Add([PSCustomObject]@{
            RelPath   = $f.Name
            FullName  = $f.FullName
            Length    = $f.Length
            TicksUtc  = $f.LastWriteTimeUtc.Ticks
        })
    }
}

foreach ($sub in @('ModData', 'ModConfigs')) {
    $srcSub = Join-Path $SaveDir $sub
    if (Test-Path -LiteralPath $srcSub) {
        $subFiles = @(Get-ChildItem -LiteralPath $srcSub -Recurse -File -ErrorAction SilentlyContinue)
        foreach ($sf in $subFiles) {
            $rel = $sf.FullName.Substring($SaveDir.Length + 1).Replace('\', '/')
            $itemsToBackup.Add([PSCustomObject]@{
                RelPath  = $rel
                FullName = $sf.FullName
                Length   = $sf.Length
                TicksUtc = $sf.LastWriteTimeUtc.Ticks
            })
        }
    }
}

# Compute deterministic metadata fingerprint (Name|Length|LastWriteUtcTicks) to avoid redundant SSD writes
$sortedEntries = $itemsToBackup | Sort-Object RelPath | ForEach-Object { "{0}|{1}|{2}" -f $_.RelPath, $_.Length, $_.TicksUtc }
$fpString = ($sortedEntries -join "`n")
$sha = [System.Security.Cryptography.SHA256]::Create()
try {
    $fpBytes = $sha.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($fpString))
    $stateFingerprint = ([BitConverter]::ToString($fpBytes)).Replace('-', '')
} finally {
    $sha.Dispose()
}

# Check latest existing backup manifest: if unchanged, skip writing completely (0 bytes written to disk)
if (-not $Force -and (Test-Path -LiteralPath $BackupRoot)) {
    $latestDir = Get-ChildItem -LiteralPath $BackupRoot -Directory -ErrorAction SilentlyContinue |
        Sort-Object Name -Descending | Select-Object -First 1
    if ($latestDir) {
        $latestManifestPath = Join-Path $latestDir.FullName 'backup-manifest.json'
        if (Test-Path -LiteralPath $latestManifestPath) {
            try {
                $latestManifest = Get-Content -LiteralPath $latestManifestPath -Raw -Encoding utf8 | ConvertFrom-Json
                if ($latestManifest.state_fingerprint -and $latestManifest.state_fingerprint -eq $stateFingerprint) {
                    return [PSCustomObject]@{
                        Ok               = $true
                        SkippedUnchanged = $true
                        BackupDir        = $latestDir.FullName
                        FileCount        = 0
                        TotalBytes       = [int64]0
                        TotalMB          = 0.0
                        StateFingerprint = $stateFingerprint
                    }
                }
            } catch {
                # Legacy or unreadable manifest — proceed with a fresh backup
            }
        }
    }
}

# Saves changed (or first backup): write new timestamped snapshot
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$destDir = Join-Path $BackupRoot $stamp
$null = New-Item -Path $destDir -ItemType Directory -Force

$copiedFiles = 0
$totalBytes = [int64]0
foreach ($item in $itemsToBackup) {
    $dstPath = Join-Path $destDir ($item.RelPath.Replace('/', '\'))
    $dstParent = Split-Path -Parent $dstPath
    if (-not (Test-Path -LiteralPath $dstParent)) {
        $null = New-Item -Path $dstParent -ItemType Directory -Force
    }
    Copy-Item -LiteralPath $item.FullName -Destination $dstPath -Force
    $copiedFiles++
    $totalBytes += $item.Length
}

$hashes = [ordered]@{}
foreach ($keyFile in @('SaveFile.es3', 'saves_index.es3')) {
    $kp = Join-Path $destDir $keyFile
    if (Test-Path -LiteralPath $kp) {
        $hashes[$keyFile] = (Get-FileHash -LiteralPath $kp -Algorithm SHA256).Hash
    }
}

$manifest = [ordered]@{
    schema_version    = 2
    created_at_utc    = [datetime]::UtcNow.ToString('o')
    source_dir        = $SaveDir
    backup_dir        = $destDir
    full_backup       = [bool]$FullSaveBackup
    file_count        = $copiedFiles
    total_bytes       = $totalBytes
    state_fingerprint = $stateFingerprint
    core_sha256       = $hashes
}
$manifest | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $destDir 'backup-manifest.json') -Encoding utf8

# Auto-prune old backups beyond KeepCount
if ($KeepCount -gt 0 -and (Test-Path -LiteralPath $BackupRoot)) {
    $allBackups = @(Get-ChildItem -LiteralPath $BackupRoot -Directory | Sort-Object Name -Descending)
    if ($allBackups.Count -gt $KeepCount) {
        $toDelete = $allBackups | Select-Object -Skip $KeepCount
        foreach ($old in $toDelete) {
            Remove-Item -LiteralPath $old.FullName -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

[PSCustomObject]@{
    Ok               = ($copiedFiles -gt 0)
    SkippedUnchanged = $false
    BackupDir        = $destDir
    FileCount        = $copiedFiles
    TotalBytes       = $totalBytes
    TotalMB          = [math]::Round($totalBytes / 1MB, 2)
    StateFingerprint = $stateFingerprint
}
