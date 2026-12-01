param(
    [string]$Version = '0.1.0',
    [string]$GameDir = '',
    [string]$CompilerPath = '',
    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'scripts\Resolve-GameDir.ps1')
$GameDir = Resolve-ProbablyStolenGameDir -ExplicitGameDir $GameDir

if (-not $SkipBuild) {
    Write-Output "=== [1/3] Building v$Version ==="
    & (Join-Path $PSScriptRoot 'build.ps1') -Version $Version -GameDir $GameDir -CompilerPath $CompilerPath
}

Write-Output "=== [2/3] Running Official ModScanner + Protocol Verification Gate ==="
& (Join-Path $PSScriptRoot 'verify.ps1') -Version $Version -GameDir $GameDir -CompilerPath $CompilerPath

$stageParent = Join-Path $PSScriptRoot "bin\$Version\stage"
$stageMod = Join-Path $stageParent 'ps_mcp_bridge'
if (-not (Test-Path -LiteralPath (Join-Path $stageMod 'ProbablyStolen.MCP.dll'))) {
    throw "Staged mod folder missing: $stageMod"
}

$distDir = Join-Path $PSScriptRoot "dist\$Version"
$null = New-Item -Path $distDir -ItemType Directory -Force
$zipPath = Join-Path $distDir "ProbablyStolen.MCP-$Version.zip"
if (Test-Path -LiteralPath $zipPath) {
    Remove-Item -LiteralPath $zipPath -Force
}

Write-Output "=== [3/3] Creating clean GitHub release archive ==="
Compress-Archive -Path $stageMod -DestinationPath $zipPath -CompressionLevel Optimal

$zipHash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash
$files = Get-ChildItem -LiteralPath $stageMod -Recurse -File | ForEach-Object {
    $_.FullName.Substring($stageMod.Length + 1).Replace('\', '/')
}

$manifest = [ordered]@{
    Version = $Version
    ArchivePath = $zipPath
    ArchiveSHA256 = $zipHash
    Contents = @($files)
    PackagedAtUtc = [datetime]::UtcNow.ToString('o')
    GameFilesModified = $false
}
$manifest | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $distDir 'package-record.json') -Encoding utf8
$manifest | ConvertTo-Json -Depth 4
