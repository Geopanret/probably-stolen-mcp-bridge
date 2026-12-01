param(
    [string]$Version = '0.1.0',
    [string]$GameDir = ''
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'scripts\Resolve-GameDir.ps1')
$GameDir = Resolve-ProbablyStolenGameDir -ExplicitGameDir $GameDir

$stage = Join-Path $PSScriptRoot "bin\$Version\stage\ps_mcp_bridge"
if (-not (Test-Path -LiteralPath (Join-Path $stage 'ProbablyStolen.MCP.dll'))) {
    throw "Staged build not found at $stage. Run build.ps1 first."
}

$target = Join-Path $GameDir 'Mods\ps_mcp_bridge'
$null = New-Item -Path $target -ItemType Directory -Force
Get-ChildItem -LiteralPath $target -Force | Remove-Item -Recurse -Force
Copy-Item -Path (Join-Path $stage '*') -Destination $target -Recurse -Force

Write-Output "Deployed ps_mcp_bridge v$Version to $target"
Get-ChildItem -LiteralPath $target -Recurse -File | Select-Object FullName, Length | Format-Table -AutoSize
