$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$logs = Join-Path $root 'artifacts/logs'
New-Item -ItemType Directory -Force -Path $logs | Out-Null
$client = Join-Path $root 'client'

$godot = $env:PRECISION_ARENA_GODOT
if (-not $godot -or -not (Test-Path -LiteralPath $godot -PathType Leaf)) {
    [Console]::Error.WriteLine('Set PRECISION_ARENA_GODOT to the Godot 4.7.2 .NET console executable.')
    exit 2
}

dotnet build (Join-Path $client 'PrecisionArena.Client.csproj') --configuration Debug 2>&1 | Tee-Object -FilePath (Join-Path $logs 'smoke-build.log')
if ($LASTEXITCODE -ne 0) { [Console]::Error.WriteLine("client build failed ($LASTEXITCODE)"); exit $LASTEXITCODE }

$engineError = '(?m)^[ \t]*(?:SCRIPT )?ERROR:'
$importLog = Join-Path $logs 'smoke-import.log'
Set-Content -LiteralPath $importLog -Value $null
& $godot --headless --path $client --import 2>&1 | Tee-Object -FilePath $importLog
if ($LASTEXITCODE -ne 0) { [Console]::Error.WriteLine("import failed ($LASTEXITCODE)"); exit $LASTEXITCODE }
if ((Get-Content -LiteralPath $importLog -Raw) -cmatch $engineError) {
    [Console]::Error.WriteLine("import logged an engine error (see $importLog)")
    exit 1
}

# The harness has its own frame watchdog, so the run always ends.
$log = Join-Path $logs 'smoke.log'
# Tee-Object leaves the previous log intact when the process emits nothing.
Set-Content -LiteralPath $log -Value $null
& $godot --headless --path $client res://diagnostics/smoke_test.tscn 2>&1 | Tee-Object -FilePath $log
$code = $LASTEXITCODE
$text = Get-Content -LiteralPath $log -Raw
if ($text -cmatch $engineError) {
    [Console]::Error.WriteLine("smoke logged an engine error (see $log)")
    exit 1
}
if ($code -ne 0 -or -not $text -or $text -cnotmatch '(?m)^SMOKE PASS\r?$') {
    [Console]::Error.WriteLine("smoke failed (exit $code)")
    exit 1
}
