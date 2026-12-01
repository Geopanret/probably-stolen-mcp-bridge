function Resolve-ProbablyStolenGameDir {
    param(
        [string]$ExplicitGameDir = ''
    )

    $candidates = New-Object System.Collections.Generic.List[string]
    if (-not [string]::IsNullOrWhiteSpace($ExplicitGameDir)) {
        $candidates.Add($ExplicitGameDir)
    }
    if (-not [string]::IsNullOrWhiteSpace($env:PROBABLY_STOLEN_DIR)) {
        $candidates.Add($env:PROBABLY_STOLEN_DIR)
    }

    # Check Windows Steam registry + libraryfolders.vdf
    $steamPaths = New-Object System.Collections.Generic.List[string]
    foreach ($regPath in @('HKCU:\Software\Valve\Steam', 'HKLM:\SOFTWARE\WOW6432Node\Valve\Steam', 'HKLM:\SOFTWARE\Valve\Steam')) {
        try {
            $prop = Get-ItemProperty -Path $regPath -ErrorAction SilentlyContinue
            if ($prop -and $prop.SteamPath) { $steamPaths.Add($prop.SteamPath) }
            if ($prop -and $prop.InstallPath) { $steamPaths.Add($prop.InstallPath) }
        } catch {}
    }

    foreach ($sp in ($steamPaths | Select-Object -Unique)) {
        $candidates.Add((Join-Path $sp 'steamapps\common\Probably Stolen'))
        $vdf = Join-Path $sp 'steamapps\libraryfolders.vdf'
        if (Test-Path -LiteralPath $vdf) {
            try {
                $content = Get-Content -LiteralPath $vdf -Raw -ErrorAction SilentlyContinue
                $matches = [regex]::Matches($content, '"path"\s+"([^"]+)"')
                foreach ($m in $matches) {
                    $lib = $m.Groups[1].Value.Replace('\\', '\')
                    $candidates.Add((Join-Path $lib 'steamapps\common\Probably Stolen'))
                }
            } catch {}
        }
    }

    # Common fallback locations across drives
    foreach ($drive in @('C', 'D', 'E', 'F', 'G')) {
        $candidates.Add("${drive}:\Program Files (x86)\Steam\steamapps\common\Probably Stolen")
        $candidates.Add("${drive}:\Steam\steamapps\common\Probably Stolen")
        $candidates.Add("${drive}:\SteamLibrary\steamapps\common\Probably Stolen")
        $candidates.Add("${drive}:\Games\Steam\steamapps\common\Probably Stolen")
    }

    foreach ($dir in ($candidates | Select-Object -Unique)) {
        if ([string]::IsNullOrWhiteSpace($dir)) { continue }
        try {
            if (-not (Test-Path -LiteralPath $dir -ErrorAction SilentlyContinue)) { continue }
            $asm = Join-Path $dir 'Probably Stolen_Data\Managed\Assembly-CSharp.dll'
            if (Test-Path -LiteralPath $asm -ErrorAction SilentlyContinue) {
                return $dir
            }
        } catch {
            # Ignore unmounted or inaccessible drives (e.g. offline drive letters in libraryfolders.vdf)
        }
    }

    throw "Could not locate Probably Stolen installation directory. Pass -GameDir '<path>' or set `$env:PROBABLY_STOLEN_DIR."
}
