# Export only. The explicit run.py --live step is the only one that signs in.
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../../..')).Path
$godot = $env:PRECISION_ARENA_GODOT
if (-not $godot) { throw 'Set PRECISION_ARENA_GODOT to the pinned .NET console executable.' }
$id = [datetime]::UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'")
$base = Join-Path $root 'artifacts/spikes/aot-steam'
New-Item -ItemType Directory -Path $base -Force | Out-Null
$run = (New-Item -ItemType Directory -Path (Join-Path $base $id)).FullName
Write-Output "Export ID $id"
$oldPath = $env:PATH
$oldSwitch = $env:PA_PROBE_AOT
try {
    # R1 found that the linker lookup needs vswhere on PATH.
    $env:PATH = "$(Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer');$oldPath"
    & $godot --headless --path $PSScriptRoot --import *> "$run/import.log"
    if ($LASTEXITCODE) { throw "Import failed, see $run/import.log" }

    foreach ($variant in 'ordinary', 'nativeaot') {
        $env:PA_PROBE_AOT = if ($variant -eq 'ordinary') { '0' } else { '1' }
        $out = (New-Item -ItemType Directory -Path (Join-Path $run $variant)).FullName
        $start = [datetime]::UtcNow
        & $godot --headless --path $PSScriptRoot --export-release 'Windows Desktop' "$out/SteamProbe.exe" --log-file "$run/$variant.log" *> "$run/$variant-console.log"
        $code = $LASTEXITCODE
        $log = Get-ChildItem -Path "$env:APPDATA/Godot/mono/build_logs/*_ExportRelease/msbuild_log.txt" |
            Where-Object { $_.LastWriteTimeUtc -ge $start.AddSeconds(-1) -and (Select-String -LiteralPath $_.FullName -SimpleMatch 'SteamProbe.csproj' -Quiet) } |
            Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
        if (-not $log) { throw "No fresh SteamProbe build log. See $run/$variant-console.log" }
        Copy-Item -LiteralPath $log.FullName -Destination "$run/$variant-build.log"
        $warnings = @(Select-String -LiteralPath $log.FullName -Pattern 'warning (IL\d{4}): (.*?) \[' |
            ForEach-Object { $_.Matches[0].Groups[1].Value + ' ' + $_.Matches[0].Groups[2].Value } |
            Sort-Object -Unique)
        $warnings | Set-Content -LiteralPath "$run/$variant-warnings.txt"

        # Godot can exit successfully on a publish failure.
        $library = Join-Path $out 'data_SteamProbe_windows_x86_64/SteamProbe.dll'
        if ($code -or (Select-String -LiteralPath "$run/$variant.log" -Pattern '^ERROR:' -Quiet) -or
            !(Test-Path "$out/SteamProbe.exe") -or !(Test-Path "$out/SteamProbe.pck") -or !(Test-Path $library)) {
            throw "Failed $variant export. See $run/$variant-build.log"
        }
        $stream = [IO.File]::OpenRead($library)
        try {
            $pe = [System.Reflection.PortableExecutable.PEReader]::new($stream)
            try {
                if ($pe.PEHeaders.CoffHeader.Machine -ne 'Amd64' -or $pe.HasMetadata -ne ($variant -eq 'ordinary')) {
                    throw "Unexpected PE format for $variant"
                }
            }
            finally { $pe.Dispose() }
        }
        finally { $stream.Dispose() }
        Write-Output "$variant passed, $($warnings.Count) distinct linker warnings"
    }
}
finally {
    $env:PATH = $oldPath
    $env:PA_PROBE_AOT = $oldSwitch
}
