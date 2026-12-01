param(
    [string]$SaveDir = '',
    [string]$BackupRoot = '',
    [int]$KeepCount = 15,
    [switch]$FullSaveBackup
)

$ErrorActionPreference = 'Stop'

if (-not $SaveDir) {
    $SaveDir = Join-Path $env:USERPROFILE 'AppData\LocalLow\Questing Goose Studio\Probably Stolen'
}
if (-not (Test-Path -LiteralPath $SaveDir)) {
    throw "Probably Stolen save directory not found: $SaveDir"
}

$projectRoot = Split-Path -Parent $PSScriptRoot
if (-not $BackupRoot) {
    $BackupRoot = Join-Path $projectRoot '.save_backups'
}

$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$destDir = Join-Path $BackupRoot $stamp
$null = New-Item -Path $destDir -ItemType Directory -Force

$copiedFiles = 0
$totalBytes = [int64]0
$cutoff = (Get-Date).AddHours(-24)

# 1. Copy active .es3 save files (SaveFile.es3, saves_index.es3, save_<slot>.es3, plus any .es3 modified in last 24h)
$es3Files = Get-ChildItem -LiteralPath $SaveDir -Filter '*.es3' -File -ErrorAction SilentlyContinue
foreach ($f in $es3Files) {
    $isCore = ($f.Name -eq 'SaveFile.es3') -or ($f.Name -eq 'saves_index.es3') -or ($f.Name -match '^save_\d+\.es3$')
    $isRecent = $f.LastWriteTime -ge $cutoff
    if ($FullSaveBackup -or $isCore -or $isRecent) {
        Copy-Item -LiteralPath $f.FullName -Destination (Join-Path $destDir $f.Name) -Force
        $copiedFiles++
        $totalBytes += $f.Length
    }
}

# 2. Copy ModData and ModConfigs folders
foreach ($sub in @('ModData', 'ModConfigs')) {
    $srcSub = Join-Path $SaveDir $sub
    if (Test-Path -LiteralPath $srcSub) {
        $dstSub = Join-Path $destDir $sub
        Copy-Item -LiteralPath $srcSub -Destination $dstSub -Recurse -Force
        $subFiles = @(Get-ChildItem -LiteralPath $dstSub -Recurse -File -ErrorAction SilentlyContinue)
        $copiedFiles += $subFiles.Count
        foreach ($sf in $subFiles) { $totalBytes += $sf.Length }
    }
}

# 3. Write versioned backup manifest
$hashes = [ordered]@{}
foreach ($keyFile in @('SaveFile.es3', 'saves_index.es3')) {
    $kp = Join-Path $destDir $keyFile
    if (Test-Path -LiteralPath $kp) {
        $hashes[$keyFile] = (Get-FileHash -LiteralPath $kp -Algorithm SHA256).Hash
    }
}

$manifest = [ordered]@{
    schema_version = 1
    created_at_utc = [datetime]::UtcNow.ToString('o')
    source_dir     = $SaveDir
    backup_dir     = $destDir
    full_backup    = [bool]$FullSaveBackup
    file_count     = $copiedFiles
    total_bytes    = $totalBytes
    core_sha256    = $hashes
}
$manifest | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $destDir 'backup-manifest.json') -Encoding utf8

# 4. Auto-prune old backups beyond KeepCount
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
    Ok         = ($copiedFiles -gt 0)
    BackupDir  = $destDir
    FileCount  = $copiedFiles
    TotalBytes = $totalBytes
    TotalMB    = [math]::Round($totalBytes / 1MB, 2)
}
