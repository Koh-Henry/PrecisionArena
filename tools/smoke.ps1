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

& $godot --headless --path $client --import 2>&1 | Tee-Object -FilePath (Join-Path $logs 'smoke-import.log')
if ($LASTEXITCODE -ne 0) { [Console]::Error.WriteLine("import failed ($LASTEXITCODE)"); exit $LASTEXITCODE }

# The harness has its own frame watchdog, so the run always ends.
$log = Join-Path $logs 'smoke.log'
& $godot --headless --path $client res://diagnostics/smoke_test.tscn 2>&1 | Tee-Object -FilePath $log
$code = $LASTEXITCODE
$text = Get-Content -LiteralPath $log -Raw
if ($code -ne 0 -or $text -notmatch 'SMOKE PASS') {
    [Console]::Error.WriteLine("smoke failed (exit $code)")
    exit 1
}
