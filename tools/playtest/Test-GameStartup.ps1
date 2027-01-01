# Run a normal startup from an unrelated working directory with an existing, valid History.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Game,
    [Parameter(Mandatory)][string]$Log,
    [ValidateSet('none', 'files_match', 'files_changed', 'check_unavailable')][string]$ExpectedClaim = 'none',
    [switch]$Ranked
)
$ErrorActionPreference = 'Stop'
$process = $null
$profilePath = [IO.Directory]::CreateTempSubdirectory('pa-startup-').FullName
try {
    $data = Join-Path $profilePath 'Godot/app_userdata/Precision Arena'
    [IO.Directory]::CreateDirectory($data) | Out-Null
    $history = Join-Path $data 'practice_history_v1.json'
    $v1 = [IO.File]::ReadAllBytes((Join-Path $PSScriptRoot 'history-v1.json'))
    [IO.File]::WriteAllBytes($history, $v1)
    $info = [Diagnostics.ProcessStartInfo]::new($Game)
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.WorkingDirectory = $profilePath
    $info.Environment['APPDATA'] = $profilePath
    $info.Environment['LOCALAPPDATA'] = $profilePath
    # Main checks the resolved user:// before loading settings or History.
    $info.Environment['PA_STARTUP_DATA_DIRECTORY'] = $data
    $frames = $ExpectedClaim -eq 'none' ? '120' : '500'
    foreach ($arg in '--headless', '--quit-after', $frames, '--log-file', $Log) { $info.ArgumentList.Add($arg) }
    if (Test-Path -LiteralPath $Log) { Remove-Item -LiteralPath $Log }
    $process = [Diagnostics.Process]::Start($info)
    if (!$process.WaitForExit(60000)) {
        $process.Kill($true)
        $process.WaitForExit()
        throw 'Game startup timed out'
    }
    if ($process.ExitCode -ne 0) { throw "Game startup exited $($process.ExitCode). See $Log" }
    $lines = [IO.File]::ReadAllLines($Log)
    if (!($lines -cmatch '^M2 OK\b') -or !($lines -cmatch '^Protection: ') -or
        $lines -match 'SCRIPT ERROR|ERROR:') {
        throw "Game failed normal startup. See $Log"
    }
    if ($ExpectedClaim -eq 'none' ? !$lines.Contains('Protection: unprotected (none)') :
        !($lines -cmatch "^Package check: $ExpectedClaim ")) {
        throw "Expected $ExpectedClaim at the menu. See $Log"
    }
    if (!$lines.Contains('PA menu history v1 count=1') -or
        ![Linq.Enumerable]::SequenceEqual[byte]($v1, [IO.File]::ReadAllBytes($history))) {
        throw "The menu must load one v1 History entry and preserve the original bytes. See $Log"
    }
    if ($Ranked -and !$lines.Contains('PA Ranked menu ready v1')) {
        throw "Missing PA Ranked menu ready v1. Use a Ranked-capable export. See $Log"
    }
}
finally {
    if ($process) { $process.Dispose() }
    if ([IO.Path]::GetDirectoryName($profilePath) -ne [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath())) {
        throw 'Unexpected startup profile directory.'
    }
    Remove-Item -LiteralPath $profilePath -Recurse -Force
}
