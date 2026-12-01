param(
    [string]$Version = '0.1.1',
    [string]$GameDir = '',
    [string]$CompilerPath = '',
    [switch]$CompileOnly
)

$ErrorActionPreference = 'Stop'

$projectRoot = Split-Path -Parent $PSScriptRoot
. (Join-Path $projectRoot 'scripts\Resolve-GameDir.ps1')
$GameDir = Resolve-ProbablyStolenGameDir -ExplicitGameDir $GameDir
$managed = Join-Path $GameDir 'Probably Stolen_Data\Managed'
$stage = Join-Path $projectRoot "bin\$Version\stage\ps_mcp_bridge"
$modDll = Join-Path $stage 'ProbablyStolen.MCP.dll'
if (-not (Test-Path -LiteralPath $modDll)) {
    throw "Staged DLL not found: $modDll. Run build.ps1 first."
}

$net8RuntimeDir = 'C:\Program Files\dotnet\shared\Microsoft.NETCore.App\8.0.28'
if (-not (Test-Path -LiteralPath $net8RuntimeDir)) {
    $net8RuntimeDir = Get-ChildItem 'C:\Program Files\dotnet\shared\Microsoft.NETCore.App' -Directory |
        Sort-Object Name -Descending | Select-Object -First 1 -ExpandProperty FullName
}
if (-not $net8RuntimeDir) { throw 'No Microsoft.NETCore.App runtime found under C:\Program Files\dotnet\shared.' }

if (-not $CompilerPath) {
    $candidates = @(
        'C:\Program Files (x86)\Microsoft Visual Studio\18\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe',
        'C:\Program Files\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe',
        'C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\Roslyn\csc.exe'
    )
    $CompilerPath = $candidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
}
if (-not $CompilerPath) { throw 'Roslyn csc.exe not found.' }

$outDir = Join-Path $projectRoot "obj\$Version\selftest"
$null = New-Item -Path $outDir -ItemType Directory -Force
$exeDll = Join-Path $outDir 'M1SelfTest.dll'

# Compile M1SelfTest against .NET runtime + game Managed + our compiled Mod DLL
$runtimeRefs = @(
    'System.Private.CoreLib.dll',
    'System.Private.Uri.dll',
    'mscorlib.dll',
    'System.Runtime.dll',
    'System.Console.dll',
    'System.Collections.dll',
    'System.Linq.dll',
    'System.Net.Http.dll',
    'System.Net.Primitives.dll',
    'System.Threading.Thread.dll',
    'System.Threading.dll',
    'netstandard.dll'
)

$argsList = @(
    '/nologo',
    '/noconfig',
    '/nostdlib+',
    '/target:exe',
    '/langversion:latest',
    "/out:$exeDll",
    "/reference:$modDll",
    "/reference:$(Join-Path $managed 'Assembly-CSharp.dll')",
    "/reference:$(Join-Path $managed 'Newtonsoft.Json.dll')",
    "/reference:$(Join-Path $managed 'UnityEngine.CoreModule.dll')"
)
foreach ($r in $runtimeRefs) {
    $p = Join-Path $net8RuntimeDir $r
    if (Test-Path -LiteralPath $p) { $argsList += "/reference:$p" }
}
$argsList += (Join-Path $PSScriptRoot 'M1SelfTest.cs')

& $CompilerPath @argsList
if ($LASTEXITCODE -ne 0) { throw 'Failed to compile M1SelfTest.cs' }

# Write .runtimeconfig.json so `dotnet M1SelfTest.dll` runs on .NET 8 runtime
$tfmVersion = Split-Path -Leaf $net8RuntimeDir
$majorMinor = ($tfmVersion -split '\.')[0..1] -join '.'
@"
{
  "runtimeOptions": {
    "tfm": "net$majorMinor",
    "framework": {
      "name": "Microsoft.NETCore.App",
      "version": "$tfmVersion"
    },
    "additionalProbingPaths": [
      "$($managed.Replace('\','\\'))",
      "$($stage.Replace('\','\\'))"
    ]
  }
}
"@ | Set-Content -LiteralPath (Join-Path $outDir 'M1SelfTest.runtimeconfig.json') -Encoding utf8

# Copy only the needed DLLs into outDir for clean assembly resolution in dotnet host
foreach ($dep in @('ProbablyStolen.MCP.dll')) {
    Copy-Item -LiteralPath (Join-Path $stage $dep) -Destination $outDir -Force
}
foreach ($dep in @('Assembly-CSharp.dll','DseCecil.dll','Mono.Cecil.dll','Mono.Cecil.Rocks.dll','Newtonsoft.Json.dll','UnityEngine.dll','UnityEngine.CoreModule.dll','UnityEngine.ImageConversionModule.dll','UnityEngine.IMGUIModule.dll','0Harmony.dll','UnityEngine.InputLegacyModule.dll','UnityEngine.UI.dll','UnityEngine.UIModule.dll','Unity.TextMeshPro.dll')) {
    $src = Join-Path $managed $dep
    if (Test-Path -LiteralPath $src) {
        Copy-Item -LiteralPath $src -Destination $outDir -Force
    }
}

if ($CompileOnly) {
    Write-Output "Compiled self-test harness: $exeDll"
    exit 0
}

& dotnet $exeDll $managed $stage
if ($LASTEXITCODE -ne 0) { throw "M1SelfTest failed with exit code $LASTEXITCODE" }
