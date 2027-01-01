[CmdletBinding()]
param(
    # Export the same project without NativeAOT, as the ordinary build the AOT one is compared with.
    [switch]$Jit,
    # Timed launches; the first one is reported apart, since it runs with a cold file cache.
    [int]$Runs = 11,
    # Enable the runtime JSON reflection default. Both replay readers still use generated metadata.
    [switch]$ReflectionJson
)
# Exports the spike as a NativeAOT release build into artifacts/spikes/nativeaot/<runId>/, runs it headless on a golden
# replay, times process start to exit, and inventories the output for comparison with the ordinary release export.
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../../..')).Path
$godot = $env:PRECISION_ARENA_GODOT
if (-not $godot) { throw 'Set PRECISION_ARENA_GODOT' }
$runId = [DateTime]::UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", [Globalization.CultureInfo]::InvariantCulture)
if ($Jit) { $runId += '-jit' }
if ($ReflectionJson) { $runId += '-reflection-json' }
$env:NATIVEAOT_SPIKE_REFLECTION_JSON = $ReflectionJson ? '1' : '0'
$env:NATIVEAOT_SPIKE_JIT = $Jit ? '1' : '0'
$out = Join-Path $root "artifacts/spikes/nativeaot/$runId"
New-Item -ItemType Directory -Force -Path $out | Out-Null
$log = Join-Path $out 'export.log'
# vcvarsall.bat calls vswhere.exe by name. When it is not on PATH, NativeAOT's linker lookup takes the error text for part of the linker's path.
$env:PATH = "$(Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer');$env:PATH"

if (-not (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'NativeAotSpike.sln'))) {
    dotnet new sln --name NativeAotSpike --format sln --output $PSScriptRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    dotnet sln (Join-Path $PSScriptRoot 'NativeAotSpike.sln') add (Join-Path $PSScriptRoot 'NativeAotSpike.csproj')
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

& $godot --headless --path $PSScriptRoot --import 2>&1 | Out-Host
$importCode = $LASTEXITCODE
if ($importCode -ne 0) { Write-Output "RESULT import failed (exit $importCode)"; exit $importCode }
& $godot --headless --path $PSScriptRoot --export-release 'Windows Desktop' (Join-Path $out 'NativeAotSpike.exe') --log-file $log 2>&1 | Out-Host
$exportCode = $LASTEXITCODE
# Godot keeps the compiler output, and so the trimming/AOT warnings, in its own build log rather than the export log.
$buildLog = Get-ChildItem (Join-Path $env:APPDATA 'Godot/mono/build_logs/*_ExportRelease/msbuild_log.txt') | Sort-Object LastWriteTime | Select-Object -Last 1
Copy-Item -LiteralPath $buildLog.FullName -Destination (Join-Path $out 'msbuild_log.txt')
$warnings = @(Select-String -LiteralPath $buildLog.FullName -Pattern 'warning (IL\d{4}): (.*?) \[' | ForEach-Object { "$($_.Matches[0].Groups[1].Value) $($_.Matches[0].Groups[2].Value)" } | Sort-Object -Unique)
$warnings | Set-Content -LiteralPath (Join-Path $out 'warnings.txt')
Write-Output "export exit $exportCode; $($warnings.Count) distinct trimming/AOT warnings (warnings.txt)"
$warnings | Group-Object { $_.Substring(0, 6) } | ForEach-Object { Write-Output "  $($_.Name) x$($_.Count)" }
# Godot 4.7.2 exits 0 even when its dotnet publish fails: it logs the error and still writes an exe and PCK without
# the game assembly. Any ERROR line in the export log therefore fails the export.
$exportErrors = @(Select-String -LiteralPath $log -Pattern '^ERROR:' | ForEach-Object { $_.Line.Trim() })
$exportErrors | ForEach-Object { Write-Output "export $_" }
if ($exportCode -ne 0 -or $exportErrors.Count -gt 0 -or -not (Test-Path -LiteralPath (Join-Path $out 'NativeAotSpike.exe'))) { Write-Output 'RESULT export failed'; exit 1 }

# No shots at all, then shots, rejections and per-target seeds.
$fixtures = 'static_zero_shots.json', 'chaos_mixed.json' | ForEach-Object { "--fixture=$(Join-Path $root 'tests/fixtures/golden_rounds' $_)" }
$runLog = Join-Path $out 'run.log'
$psi = [Diagnostics.ProcessStartInfo]::new((Join-Path $out 'NativeAotSpike.exe'))
foreach ($a in @('--headless', '--log-file', $runLog, '--') + $fixtures) { $psi.ArgumentList.Add($a) }
$psi.UseShellExecute = $false
$times = @()
$failed = 0
for ($i = 0; $i -lt $Runs; $i++) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $p = [Diagnostics.Process]::Start($psi)
    if (-not $p.WaitForExit(20000)) { $p.Kill($true); Get-Content -LiteralPath $runLog -ErrorAction SilentlyContinue; Write-Output 'RESULT run timed out'; exit 1 }
    $times += [int]$timer.Elapsed.TotalMilliseconds
    if ($p.ExitCode -ne 0) { $failed++ }
}
Get-Content -LiteralPath $runLog | Select-String 'AOT' | ForEach-Object { $_.Line }
$warm = @($times | Select-Object -Skip 1 | Sort-Object)
Write-Output "$Runs runs, $failed failed, last exit $($p.ExitCode); process start to exit: first $($times[0]) ms, then min $($warm[0]) / median $($warm[[int][Math]::Floor($warm.Count / 2)]) / max $($warm[-1]) ms"

dotnet run --project (Join-Path $root 'tools/DevTools') -c Release -- inventory $out --config release --build-id "nativeaot-$runId" --out "$out.inventory.json"
$inventoryCode = $LASTEXITCODE
if ($inventoryCode -ne 0) { Write-Output "RESULT inventory failed (exit $inventoryCode)"; exit $inventoryCode }
$files = Get-ChildItem -LiteralPath $out -Recurse -File | Where-Object { $_.Name -notin 'export.log', 'run.log', 'msbuild_log.txt', 'warnings.txt' }
Write-Output "files $($files.Count), bytes $(($files | Measure-Object Length -Sum).Sum)"
Write-Output "RESULT $(if ($failed -eq 0) { 'passed' } else { 'failed' })"
exit ($failed -eq 0 ? 0 : 1)
