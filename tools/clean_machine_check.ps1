# Clean-machine check for one release zip. Runs on Windows PowerShell 5.1, the only shell a clean Windows has:
# no ternary, no null-coalescing, no pwsh-only parameters. clean_machine.ps1 copies it beside the zip as check.ps1.
param(
    [string]$InputDir = 'C:\PA-Input',
    [string]$EvidenceDir = 'C:\PA-Evidence',
    [string]$Target = 'C:\PA Test With Spaces',
    # After manual play: copy the game's log, history and settings into the evidence folder, then stop.
    [switch]$Collect
)
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force -Path $EvidenceDir | Out-Null
$userData = Join-Path $env:APPDATA 'Godot\app_userdata\Precision Arena'

if ($Collect) {
    $copy = Join-Path $EvidenceDir 'user-data'
    New-Item -ItemType Directory -Force -Path $copy | Out-Null
    foreach ($item in 'logs', 'practice_history_v1.json', 'practice_history_v1.json.bak', 'settings.cfg') {
        $source = Join-Path $userData $item
        if (Test-Path -LiteralPath $source) { Copy-Item -LiteralPath $source -Destination $copy -Recurse -Force }
    }
    Write-Output "Collected user data into $copy"
    return
}

Start-Transcript -LiteralPath (Join-Path $EvidenceDir 'check-transcript.txt') -Force | Out-Null
$results = New-Object System.Collections.Generic.List[string]
function Add-Result([string]$row, [bool]$passed, [string]$detail) {
    $state = 'FAIL'
    if ($passed) { $state = 'PASS' }
    $line = "$row $state $detail"
    $results.Add($line)
    Write-Output $line
}

function Invoke-Smoke([string]$exe, [string]$workingDirectory, [string]$log) {
    if (Test-Path -LiteralPath $log) { Remove-Item -LiteralPath $log }
    $p = Start-Process -FilePath $exe -ArgumentList @('--headless', '--log-file', "`"$log`"", '--', '--m0-smoke') -WorkingDirectory $workingDirectory -PassThru
    $null = $p.Handle
    if (-not $p.WaitForExit(60000)) {
        $p.Kill()
        return 'did not exit within 60 s'
    }
    $text = ''
    if (Test-Path -LiteralPath $log) { $text = Get-Content -LiteralPath $log -Raw }
    if ($p.ExitCode -ne 0) { return "exit code $($p.ExitCode)" }
    if ($text -notmatch 'M2 OK') { return 'no M2 OK line' }
    if ($text -match 'SCRIPT ERROR|ERROR:') { return 'an error line was logged' }
    return $null
}

# Environment record (E8 also needs the renderer line from the game's own log after visible play).
$os = Get-CimInstance Win32_OperatingSystem
Write-Output "OS: $($os.Caption) $($os.Version) build $($os.BuildNumber)"
foreach ($gpu in Get-CimInstance Win32_VideoController) { Write-Output "GPU: $($gpu.Name) driver $($gpu.DriverVersion)" }
Write-Output "PowerShell: $($PSVersionTable.PSVersion)"

# E1: no editor, SDK or separately installed .NET.
$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
$programDotnet = Test-Path -LiteralPath (Join-Path $env:ProgramFiles 'dotnet')
$godot = Get-Command 'godot*' -ErrorAction SilentlyContinue
Add-Result 'E1' ((-not $dotnet) -and (-not $programDotnet) -and (-not $godot)) "dotnet on PATH: $([bool]$dotnet); Program Files\dotnet: $programDotnet; godot on PATH: $([bool]$godot)"

# E2: the zip matches its recorded hash and extracts to a path with spaces.
$zip = Get-ChildItem -LiteralPath $InputDir -Filter 'PrecisionArena-*-win-x64-release.zip' | Select-Object -First 1
if (-not $zip) { throw "no release zip in $InputDir" }
$expected = ((Get-Content -LiteralPath "$($zip.FullName).sha256" -Raw).Trim() -split '\s+')[0].ToLowerInvariant()
$actual = (Get-FileHash -LiteralPath $zip.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
if (Test-Path -LiteralPath $Target) {
    $isEmpty = -not (Get-ChildItem -LiteralPath $Target -Force | Select-Object -First 1)
    $isPrevious = Test-Path -LiteralPath (Join-Path $Target 'PrecisionArena.exe')
    if (-not ($isEmpty -or $isPrevious)) { throw "refusing to replace '$Target': not empty and not a previous Precision Arena extraction" }
    Remove-Item -LiteralPath $Target -Recurse -Force
}
Expand-Archive -LiteralPath $zip.FullName -DestinationPath $Target
$exe = Join-Path $Target 'PrecisionArena.exe'
Add-Result 'E2' (($expected -eq $actual) -and (Test-Path -LiteralPath $exe)) "$($zip.Name) sha256 $actual (expected $expected), extracted to '$Target'"

# E3: headless smoke from the install folder; E6 (headless part): the same from another working directory.
$e3 = Invoke-Smoke $exe $Target (Join-Path $EvidenceDir 'smoke.log')
Add-Result 'E3' ($null -eq $e3) "$e3"
$e6 = Invoke-Smoke $exe $env:TEMP (Join-Path $EvidenceDir 'smoke-other-cwd.log')
Add-Result 'E6-headless' ($null -eq $e6) "$e6"

$results | Set-Content -LiteralPath (Join-Path $EvidenceDir 'check-results.txt') -Encoding UTF8
Write-Output ''
Write-Output "Now play visibly: & '$exe'"
Write-Output 'E4 both modes menu to results; E5 restart, Escape, a settings change, quit, relaunch: history and settings persist;'
Write-Output 'E6 launch from another folder; E7 offline throughout; E8 note the renderer line from the log.'
Write-Output "Then run: powershell -ExecutionPolicy Bypass -File '$PSCommandPath' -Collect -EvidenceDir '$EvidenceDir', and save a screenshot there."
Stop-Transcript | Out-Null
