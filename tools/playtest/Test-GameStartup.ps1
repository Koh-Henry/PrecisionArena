# Run a normal startup from an unrelated working directory with an existing, valid History.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Game, [Parameter(Mandatory)][string]$Log,
    [string]$ExpectedClaim = 'none')
$ErrorActionPreference = 'Stop'
$profilePath = [IO.Directory]::CreateTempSubdirectory('pa-startup-').FullName
try {
    $data = Join-Path $profilePath 'Godot/app_userdata/Precision Arena'
    [IO.Directory]::CreateDirectory($data) | Out-Null
    $history = Join-Path $data 'practice_history_v1.json'
    $v1 = '{"schemaVersion":1,"summaries":[]}'
    [IO.File]::WriteAllText($history, $v1)
    $info = [Diagnostics.ProcessStartInfo]::new($Game)
    $info.UseShellExecute = $false
    $info.WorkingDirectory = $profilePath
    $info.Environment['APPDATA'] = $profilePath
    $info.Environment['LOCALAPPDATA'] = $profilePath
    $frames = $ExpectedClaim -eq 'none' ? '120' : '500'
    foreach ($arg in '--headless', '--quit-after', $frames, '--log-file', $Log) { $info.ArgumentList.Add($arg) }
    if (Test-Path -LiteralPath $Log) { Remove-Item -LiteralPath $Log }
    $process = [Diagnostics.Process]::Start($info)
    if (!$process.WaitForExit(60000)) {
        $process.Kill($true)
        $process.WaitForExit()
        throw 'Game startup timed out'
    }
    $text = Get-Content -LiteralPath $Log -Raw
    if ($ExpectedClaim -eq 'none' ? $text -notmatch '(?m)^Protection: unprotected \(none\)' :
        $text -cnotmatch "(?m)^Package check: $ExpectedClaim ") {
        throw "Expected $ExpectedClaim at the menu. See $Log"
    }
    if ($process.ExitCode -ne 0 -or $text -notmatch 'M2 OK' -or $text -notmatch '(?m)^Protection: ' -or
        $text -match 'SCRIPT ERROR|ERROR:' -or [IO.File]::ReadAllText($history) -cne $v1) {
        throw "Game failed normal startup with existing History. See $Log"
    }
}
finally {
    Remove-Item -LiteralPath $profilePath -Recurse -Force
}
