param(
    [string]$Version = '0.1.1',
    [string]$GameDir = '',
    [string]$CompilerPath = ''
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'scripts\Resolve-GameDir.ps1')
$GameDir = Resolve-ProbablyStolenGameDir -ExplicitGameDir $GameDir

# Unified verification gate:
# 1. Official ModScanner.Scan strict whole-folder check (localFolder = false)
# 2. Loopback Streamable HTTP MCP protocol + guardrail tests (M1-M3)
& (Join-Path $PSScriptRoot 'tests\run_m1_selftest.ps1') -Version $Version -GameDir $GameDir -CompilerPath $CompilerPath
