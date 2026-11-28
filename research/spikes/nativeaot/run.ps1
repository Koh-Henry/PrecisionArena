[CmdletBinding()]
param()
# Exports the spike as a NativeAOT release build into artifacts/spikes/nativeaot/<runId>/, runs it headless on a golden
# replay, times process start to exit, and inventories the output for comparison with the ordinary release export.
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../../..')).Path
$godot = $env:PRECISION_ARENA_GODOT
if (-not $godot) { throw 'Set PRECISION_ARENA_GODOT' }
$runId = [DateTime]::UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", [Globalization.CultureInfo]::InvariantCulture)
$out = Join-Path $root "artifacts/spikes/nativeaot/$runId"
New-Item -ItemType Directory -Force -Path $out | Out-Null
$log = Join-Path $out 'export.log'

if (-not (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'NativeAotSpike.sln'))) {
    dotnet new sln --name NativeAotSpike --format sln --output $PSScriptRoot
    dotnet sln (Join-Path $PSScriptRoot 'NativeAotSpike.sln') add (Join-Path $PSScriptRoot 'NativeAotSpike.csproj')
}

& $godot --headless --path $PSScriptRoot --import 2>&1 | Out-Host
& $godot --headless --path $PSScriptRoot --export-release 'Windows Desktop' (Join-Path $out 'NativeAotSpike.exe') --log-file $log 2>&1 | Out-Host
$exportCode = $LASTEXITCODE
$warnings = Select-String -LiteralPath $log -Pattern 'IL\d{4}' | ForEach-Object { $_.Line.Trim() } | Sort-Object -Unique
Write-Output "export exit $exportCode; $($warnings.Count) distinct trimming/AOT warning lines (see $log)"
# Godot 4.7.2 exits 0 even when its dotnet publish fails: it logs the error and still writes an exe and PCK without
# the game assembly. Any ERROR line in the export log therefore fails the export.
$exportErrors = @(Select-String -LiteralPath $log -Pattern '^ERROR:' | ForEach-Object { $_.Line.Trim() })
$exportErrors | ForEach-Object { Write-Output "export $_" }
if ($exportCode -ne 0 -or $exportErrors.Count -gt 0 -or -not (Test-Path -LiteralPath (Join-Path $out 'NativeAotSpike.exe'))) { Write-Output 'RESULT export failed'; exit 1 }

$fixture = Join-Path $root 'tests/fixtures/golden_rounds/static_zero_shots.json'
$runLog = Join-Path $out 'run.log'
$psi = [Diagnostics.ProcessStartInfo]::new((Join-Path $out 'NativeAotSpike.exe'))
foreach ($a in '--headless', '--log-file', $runLog, '--', "--fixture=$fixture") { $psi.ArgumentList.Add($a) }
$psi.UseShellExecute = $false
$timer = [Diagnostics.Stopwatch]::StartNew()
$p = [Diagnostics.Process]::Start($psi)
if (-not $p.WaitForExit(60000)) { $p.Kill($true); Write-Output 'RESULT run timed out'; exit 1 }
$timer.Stop()
Get-Content -LiteralPath $runLog | Select-String 'AOT' | ForEach-Object { $_.Line }
Write-Output "run exit $($p.ExitCode), process start to exit $([int]$timer.Elapsed.TotalMilliseconds) ms"

dotnet run --project (Join-Path $root 'tools/DevTools') -c Release -- inventory $out --config release --build-id "nativeaot-$runId" --out "$out.inventory.json"
$files = Get-ChildItem -LiteralPath $out -Recurse -File | Where-Object { $_.Name -notin 'export.log', 'run.log' }
Write-Output "files $($files.Count), bytes $(($files | Measure-Object Length -Sum).Sum)"
Write-Output "RESULT $(if ($p.ExitCode -eq 0) { 'passed' } else { 'failed' })"
