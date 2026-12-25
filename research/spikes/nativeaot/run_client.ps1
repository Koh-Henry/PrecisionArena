[CmdletBinding()]
param()
# Exports a copy of the real client with NativeAOT into artifacts/spikes/nativeaot/<runId>-client/, runs --m0-smoke, then
# starts it to the menu with a history file present. The copy has its own project name, so its user:// folder is its own
# and the player's saved data is never opened.
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../../..')).Path
$godot = $env:PRECISION_ARENA_GODOT
if (-not $godot) { throw 'Set PRECISION_ARENA_GODOT' }
$name = 'PrecisionArena NativeAOT spike'
$runId = [DateTime]::UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", [Globalization.CultureInfo]::InvariantCulture) + '-client'
$run = Join-Path $root "artifacts/spikes/nativeaot/$runId"
$mirror = Join-Path $run 'src'
$out = Join-Path $run 'export'
New-Item -ItemType Directory -Force -Path $mirror, $out | Out-Null
# See run.ps1: NativeAOT's linker lookup needs vswhere.exe on PATH.
$env:PATH = "$(Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer');$env:PATH"

# 1. The copy: client/ and shared/ side by side, without build output.
foreach ($item in 'client', 'shared') {
    robocopy (Join-Path $root $item) (Join-Path $mirror $item) /E /XD bin obj .godot /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "copying $item failed ($LASTEXITCODE)" }
}
foreach ($file in 'Directory.Build.props', 'global.json', '.editorconfig') { Copy-Item -LiteralPath (Join-Path $root $file) -Destination $mirror }
$client = Join-Path $mirror 'client'

# 2. NativeAOT, with the two assemblies the spike found must be kept whole; and a user:// folder of its own.
$project = Join-Path $client 'PrecisionArena.Client.csproj'
$aot = @'
  <PropertyGroup>
    <PublishAot>true</PublishAot>
    <TrimmerSingleWarn>false</TrimmerSingleWarn>
    <TreatWarningsAsErrors>false</TreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup>
    <TrimmerRootAssembly Include="GodotSharp" />
    <TrimmerRootAssembly Include="$(TargetName)" />
  </ItemGroup>
</Project>
'@
Set-Content -LiteralPath $project -Value ((Get-Content -LiteralPath $project -Raw) -replace '</Project>\s*$', $aot.Replace('$', '$$'))
$settings = Join-Path $client 'project.godot'
$text = Get-Content -LiteralPath $settings -Raw
if ($text -notmatch 'config/name="Precision Arena"') { throw 'project.godot has an unexpected project name' }
Set-Content -LiteralPath $settings -Value ($text -replace 'config/name="Precision Arena"', "config/name=`"$name`"")

# 3. Export.
$log = Join-Path $run 'export.log'
& $godot --headless --path $client --import *> (Join-Path $run 'import.log')
& $godot --headless --path $client --export-release 'Windows Desktop' (Join-Path $out 'PrecisionArena.exe') --log-file $log *> $null
$buildLog = Get-ChildItem (Join-Path $env:APPDATA 'Godot/mono/build_logs/*_ExportRelease/msbuild_log.txt') | Sort-Object LastWriteTime | Select-Object -Last 1
Copy-Item -LiteralPath $buildLog.FullName -Destination (Join-Path $run 'msbuild_log.txt')
$errors = @(Select-String -LiteralPath $log -Pattern '^ERROR:')
$warnings = @(Select-String -LiteralPath $buildLog.FullName -Pattern 'warning (IL\d{4}): (.*?) \[' | ForEach-Object { "$($_.Matches[0].Groups[1].Value) $($_.Matches[0].Groups[2].Value)" } | Sort-Object -Unique)
$warnings | Set-Content -LiteralPath (Join-Path $run 'warnings.txt')
Write-Output "export: $($errors.Count) ERROR lines, $($warnings.Count) distinct trimming/AOT warnings"
if ($errors.Count) { Select-String -LiteralPath $buildLog.FullName -Pattern 'error \w+:' | Select-Object -First 3 -ExpandProperty Line; Write-Output 'RESULT export failed'; exit 1 }
$files = Get-ChildItem -LiteralPath $out -Recurse -File
Write-Output "files $($files.Count), bytes $(($files | Measure-Object Length -Sum).Sum)"

# 4. The scripted probe, then a normal start with a history file for the game to read.
function Start-Game([string]$label, [string[]]$arguments) {
    $gameLog = Join-Path $run "$label.log"
    $psi = [Diagnostics.ProcessStartInfo]::new((Join-Path $out 'PrecisionArena.exe'))
    foreach ($a in @('--headless', '--log-file', $gameLog) + $arguments) { $psi.ArgumentList.Add($a) }
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $p = [Diagnostics.Process]::Start($psi)
    $null = $p.StandardOutput.ReadToEndAsync()
    $null = $p.StandardError.ReadToEndAsync()
    $ended = $p.WaitForExit(30000)
    if (-not $ended) { $p.Kill($true) }
    Write-Output "== ${label}: $($ended ? "exit $($p.ExitCode)" : 'killed after 30 s')"
    Get-Content -LiteralPath $gameLog | Select-Object -Skip 1 | Where-Object { $_.Trim() } | Select-Object -First 25
}
Start-Game 'm0-smoke' @('--', '--m0-smoke')
$user = Join-Path $env:APPDATA "Godot/app_userdata/$name"
New-Item -ItemType Directory -Force -Path $user | Out-Null
Set-Content -LiteralPath (Join-Path $user 'practice_history_v1.json') -Value '{"schemaVersion":1,"summaries":[]}' -NoNewline
Start-Game 'menu' @('--quit-after', '120')
Get-ChildItem -LiteralPath $user -Recurse -File | ForEach-Object { Write-Output "user:// $($_.Name) ($($_.Length) bytes)" }
Remove-Item -LiteralPath $user -Recurse
