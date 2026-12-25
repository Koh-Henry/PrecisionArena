param(
    [string[]]$Sizes = @('1280x720', '2560x1440')
)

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

dotnet build (Join-Path $client 'PrecisionArena.Client.csproj') --configuration Debug 2>&1 | Tee-Object -FilePath (Join-Path $logs 'ui-screenshots-build.log')
if ($LASTEXITCODE -ne 0) { [Console]::Error.WriteLine("client build failed ($LASTEXITCODE)"); exit $LASTEXITCODE }

& $godot --headless --path $client --import 2>&1 | Tee-Object -FilePath (Join-Path $logs 'ui-screenshots-import.log')
if ($LASTEXITCODE -ne 0) { [Console]::Error.WriteLine("import failed ($LASTEXITCODE)"); exit $LASTEXITCODE }

$names = @(
    'menu', 'countdown', 'round', 'results', 'settings', 'history',
    'ranked-signin', 'ranked-top', 'ranked-friends', 'ranked-countdown', 'ranked-round',
    'ranked-wait', 'ranked-official', 'ranked-save-failed', 'ranked-unconfirmed'
)
$missing = 0
foreach ($size in $Sizes) {
    $out = Join-Path $root "artifacts/ui/$size"
    New-Item -ItemType Directory -Force -Path $out | Out-Null
    foreach ($name in $names) { Remove-Item -LiteralPath (Join-Path $out "$name.png") -ErrorAction SilentlyContinue }

    # Windowed on purpose: a headless run renders nothing. The harness has its own frame watchdog, so the run always ends.
    $log = Join-Path $logs "ui-screenshots-$size.log"
    & $godot --path $client --resolution $size res://diagnostics/smoke_test.tscn -- "--ui-capture=$out" 2>&1 | Tee-Object -FilePath $log
    if ($LASTEXITCODE -ne 0 -or (Get-Content -LiteralPath $log -Raw) -notmatch 'UI CAPTURE PASS') {
        [Console]::Error.WriteLine("capture at $size failed (exit $LASTEXITCODE)")
        exit 1
    }

    foreach ($name in $names) {
        $png = Join-Path $out "$name.png"
        if (Test-Path -LiteralPath $png -PathType Leaf) {
            Write-Output $png
        } else {
            [Console]::Error.WriteLine("missing $png")
            $missing++
        }
    }
}

if ($missing -gt 0) {
    [Console]::Error.WriteLine("$missing screenshot(s) missing")
    exit 1
}
