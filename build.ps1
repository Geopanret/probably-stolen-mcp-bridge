param(
    [string]$Version = '0.1.1',
    [string]$GameDir = '',
    [string]$CompilerPath = ''
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'scripts\Resolve-GameDir.ps1')
$GameDir = Resolve-ProbablyStolenGameDir -ExplicitGameDir $GameDir

$managed = Join-Path $GameDir 'Probably Stolen_Data\Managed'
if (-not (Test-Path -LiteralPath (Join-Path $managed 'Assembly-CSharp.dll'))) {
    throw "Game Managed directory not found or missing Assembly-CSharp.dll: $managed"
}

$bin = Join-Path $PSScriptRoot "bin\$Version"
$obj = Join-Path $PSScriptRoot "obj\$Version"
$null = New-Item -Path $bin, $obj -ItemType Directory -Force

$metadata = Join-Path $obj 'AssemblyMetadata.cs'
$assemblyVersion = "$Version.0"
@"
using System.Reflection;
using System.Runtime.Versioning;
[assembly: AssemblyTitle("ProbablyStolen.MCP")]
[assembly: AssemblyVersion("$assemblyVersion")]
[assembly: AssemblyFileVersion("$assemblyVersion")]
[assembly: AssemblyInformationalVersion("$Version")]
[assembly: TargetFramework(".NETStandard,Version=v2.1")]
"@ | Set-Content -LiteralPath $metadata -Encoding utf8

$sdkOutput = @(& dotnet --list-sdks 2>$null)
if ($sdkOutput.Count -gt 0) {
    & dotnet build (Join-Path $PSScriptRoot 'ProbablyStolen.MCP.csproj') -c Release `
        "-p:GameDir=$GameDir" `
        "-p:GeneratedMetadataFile=$metadata" `
        "-p:OutputPath=$bin\" `
        "-p:BaseIntermediateOutputPath=$obj\sdk\"
    if ($LASTEXITCODE -ne 0) { throw 'dotnet SDK build failed.' }
    $compilerUsed = 'dotnet-sdk'
} else {
    if (-not $CompilerPath) {
        $candidates = @(
            'C:\Program Files (x86)\Microsoft Visual Studio\18\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe',
            'C:\Program Files\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe',
            'C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\Roslyn\csc.exe',
            'C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe'
        )
        $CompilerPath = $candidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    }
    if (-not $CompilerPath -or -not (Test-Path -LiteralPath $CompilerPath)) {
        throw 'No .NET SDK or Roslyn csc.exe found. Install .NET SDK or pass -CompilerPath.'
    }

    $refs = @(
        'mscorlib.dll',
        'System.dll',
        'System.Core.dll',
        'netstandard.dll',
        'Assembly-CSharp.dll',
        '0Harmony.dll',
        'Newtonsoft.Json.dll',
        'UnityEngine.dll',
        'UnityEngine.CoreModule.dll',
        'UnityEngine.ImageConversionModule.dll',
        'UnityEngine.IMGUIModule.dll',
        'UnityEngine.InputLegacyModule.dll',
        'UnityEngine.UI.dll',
        'UnityEngine.UIModule.dll',
        'Unity.TextMeshPro.dll'
    )

    $argsList = @(
        '/nologo',
        '/noconfig',
        '/nostdlib+',
        '/target:library',
        '/langversion:latest',
        '/optimize+',
        '/deterministic+',
        '/warn:4',
        "/out:$bin\ProbablyStolen.MCP.dll"
    )

    foreach ($name in $refs) {
        $refPath = Join-Path $managed $name
        if (-not (Test-Path -LiteralPath $refPath)) {
            throw "Missing required game reference DLL: $refPath"
        }
        $argsList += "/reference:$refPath"
    }

    $srcFiles = Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src') -Recurse -Filter '*.cs' -File |
        Sort-Object FullName | ForEach-Object FullName
    $argsList += $srcFiles
    $argsList += $metadata

    & $CompilerPath @argsList
    if ($LASTEXITCODE -ne 0) { throw 'Roslyn csc.exe build failed.' }
    $compilerUsed = "roslyn:$CompilerPath"
}

# Stage clean runnable mod layout inside bin/<Version>/stage/ps_mcp_bridge/
$stage = Join-Path $bin 'stage\ps_mcp_bridge'
if (Test-Path -LiteralPath $stage) {
    Remove-Item -LiteralPath $stage -Recurse -Force
}
$null = New-Item -Path $stage, (Join-Path $stage 'Localization') -ItemType Directory -Force
Copy-Item -LiteralPath (Join-Path $bin 'ProbablyStolen.MCP.dll') -Destination $stage -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'manifest.xml') -Destination $stage -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'AGENT_GUIDE.md') -Destination $stage -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Localization\en.csv') -Destination (Join-Path $stage 'Localization') -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Localization\zh.csv') -Destination (Join-Path $stage 'Localization') -Force

$record = [ordered]@{
    Version = $Version
    Compiler = $compilerUsed
    TargetFramework = 'netstandard2.1'
    DllPath = Join-Path $bin 'ProbablyStolen.MCP.dll'
    StagePath = $stage
    DllSHA256 = (Get-FileHash -LiteralPath (Join-Path $bin 'ProbablyStolen.MCP.dll') -Algorithm SHA256).Hash
    BuiltAtUtc = [datetime]::UtcNow.ToString('o')
    GameFilesModified = $false
}
$record | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $bin 'build-record.json') -Encoding utf8
$record | ConvertTo-Json
