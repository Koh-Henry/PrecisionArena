# Clean-machine check for one release zip. Runs on Windows PowerShell 5.1, the only shell a clean Windows has:
# no ternary, no null-coalescing, no pwsh-only parameters. clean_machine.ps1 copies it beside the zip as check.ps1.
param(
    [string]$InputDir = 'C:\PA-Input',
    [string]$EvidenceDir = 'C:\PA-Evidence',
    [string]$Target = ('C:\PA Test With Spaces-' + [IO.Path]::GetRandomFileName()),
    # Exercise the automated rows on a development PC without claiming a clean environment.
    [switch]$DeveloperRehearsal,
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
function Add-Result([string]$row, [string]$state, [string]$detail) {
    $line = "$row $state $detail"
    $results.Add($line)
    Write-Output $line
}

function Invoke-Smoke([string]$exe, [string]$workingDirectory, [string]$log) {
    if (Test-Path -LiteralPath $log) { Remove-Item -LiteralPath $log }
    $p = Start-Process -FilePath $exe -ArgumentList @('--headless', '--log-file', "`"$log`"", '--', '--m0-smoke') -WorkingDirectory $workingDirectory -PassThru
    try {
        $null = $p.Handle
        if (-not $p.WaitForExit(60000)) {
            $p.Kill()
            $p.WaitForExit()
            return 'did not exit within 60 s'
        }
        if ($p.ExitCode -ne 0) { return "exit code $($p.ExitCode)" }
    }
    finally { $p.Dispose() }
    $text = ''
    if (Test-Path -LiteralPath $log) { $text = Get-Content -LiteralPath $log -Raw }
    if (-not $text -or $text -cnotmatch '(?m)^M2 OK(?::|\r?$)') { return 'no M2 OK line' }
    if ($text -match 'SCRIPT ERROR|ERROR:') { return 'an error line was logged' }
    return $null
}

$row = 'E2'
try {
    # Keep the verified file open for reading through extraction. Never replace a previous run.
    $zips = @(Get-ChildItem -LiteralPath $InputDir -File -Filter 'PrecisionArena-*-win-x64-release.zip')
    if ($zips.Count -ne 1) { throw "expected exactly one release zip in $InputDir" }
    $zip = $zips[0]
    $expected = ((Get-Content -LiteralPath "$($zip.FullName).sha256" -Raw).Trim() -split '\s+')[0]
    $stream = [IO.File]::OpenRead($zip.FullName)
    try {
        $actual = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($expected -ne $actual) { throw "$($zip.Name) SHA-256 mismatch: $actual (expected $expected)" }

        $row = 'E1'
        $os = Get-CimInstance Win32_OperatingSystem
        Write-Output "OS: $($os.Caption) $($os.Version) build $($os.BuildNumber)"
        foreach ($gpu in Get-CimInstance Win32_VideoController) { Write-Output "GPU: $($gpu.Name) driver $($gpu.DriverVersion)" }
        Write-Output "PowerShell: $($PSVersionTable.PSVersion)"
        $dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
        $programDotnet = Test-Path -LiteralPath (Join-Path $env:ProgramFiles 'dotnet')
        $godot = Get-Command 'godot*' -ErrorAction SilentlyContinue
        $environment = "dotnet on PATH: $([bool]$dotnet); Program Files\dotnet: $programDotnet; godot on PATH: $([bool]$godot)"
        if ($DeveloperRehearsal) { Add-Result $row 'REHEARSAL' $environment }
        elseif ($dotnet -or $programDotnet -or $godot) { throw $environment }
        else { Add-Result $row 'PASS' $environment }

        $row = 'E2'
        if (Test-Path -LiteralPath $Target) { throw "refusing to reuse '$Target'; choose a new extraction folder" }
        $Target = (New-Item -ItemType Directory -Path $Target).FullName
        Expand-Archive -LiteralPath $zip.FullName -DestinationPath $Target
        $exe = Join-Path $Target 'PrecisionArena.exe'
        if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw "missing $exe" }
        Add-Result $row 'PASS' "$($zip.Name) sha256 $actual, extracted to '$Target'"
    }
    finally { $stream.Dispose() }

    $row = 'E3'
    $failure = Invoke-Smoke $exe $Target (Join-Path $EvidenceDir 'smoke.log')
    if ($failure) { throw $failure }
    Add-Result $row 'PASS' 'from install folder'
    $row = 'E6-headless'
    $failure = Invoke-Smoke $exe $env:TEMP (Join-Path $EvidenceDir 'smoke-other-cwd.log')
    if ($failure) { throw $failure }
    Add-Result $row 'PASS' 'from another working directory'
}
catch {
    Add-Result $row 'FAIL' $_.Exception.Message
    exit 1
}
finally {
    try { $results | Set-Content -LiteralPath (Join-Path $EvidenceDir 'check-results.txt') -Encoding UTF8 }
    finally { Stop-Transcript | Out-Null }
}
if ($DeveloperRehearsal) {
    Write-Output 'Developer rehearsal complete. Run on a clean machine for acceptance.'
    return
}
Write-Output ''
Write-Output "Now play visibly: & '$exe'"
Write-Output 'E4 both modes menu to results; E5 restart, Escape, a settings change, quit, relaunch: history and settings persist;'
Write-Output 'E6 launch from another folder; E7 offline throughout; E8 note the renderer line from the log.'
Write-Output "Then run: powershell -ExecutionPolicy Bypass -File '$PSCommandPath' -Collect -EvidenceDir '$EvidenceDir', and save a screenshot there."
