[CmdletBinding()]
param()
# Runs the library checks on the ordinary runtime, then publishes them with NativeAOT into
# artifacts/spikes/nativeaot_libs/<runId>/ and runs them again. Report both counts and return the first failing run's code.
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../../..')).Path
$runId = [DateTime]::UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", [Globalization.CultureInfo]::InvariantCulture)
$out = Join-Path $root "artifacts/spikes/nativeaot_libs/$runId"
New-Item -ItemType Directory -Force -Path $out | Out-Null
# See research/spikes/nativeaot/run.ps1: NativeAOT's linker lookup needs vswhere.exe on PATH.
$env:PATH = "$(Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer');$env:PATH"

Write-Output '== ordinary runtime'
# PublishAot also sets AOT's feature switches for an ordinary run, so it is off here. Debug keeps the two builds' files apart.
dotnet run --project $PSScriptRoot -c Debug -p:PublishAot=false
$ordinaryCode = $LASTEXITCODE
Write-Output "exit $ordinaryCode"

Write-Output '== NativeAOT'
$log = Join-Path $out 'publish.log'
dotnet publish $PSScriptRoot -c Release -r win-x64 -o (Join-Path $out 'app') *> $log
if ($LASTEXITCODE -ne 0) { Get-Content -LiteralPath $log -Tail 15; Write-Output 'RESULT publish failed'; exit 1 }
$warnings = @(Select-String -LiteralPath $log -Pattern 'warning (IL\d{4}): (.*?) \[' | ForEach-Object { "$($_.Matches[0].Groups[1].Value) $($_.Matches[0].Groups[2].Value)" } | Sort-Object -Unique)
$warnings | Set-Content -LiteralPath (Join-Path $out 'warnings.txt')
Write-Output "$($warnings.Count) distinct trimming/AOT warnings (warnings.txt)"
& (Join-Path $out 'app/NativeAotLibs.exe')
$nativeCode = $LASTEXITCODE
Write-Output "exit $nativeCode"
exit ($ordinaryCode -ne 0 ? $ordinaryCode : $nativeCode)
