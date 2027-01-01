# Run a normal menu startup, without Steam sign-in, in a fresh child profile.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Game,
    [Parameter(Mandatory)][string]$Log,
    [switch]$Ranked
)
$ErrorActionPreference = 'Stop'
$profilePath = [IO.Directory]::CreateTempSubdirectory('pa-startup-').FullName
try {
    $start = [Diagnostics.ProcessStartInfo]::new($Game)
    $start.UseShellExecute = $false
    $start.WorkingDirectory = $profilePath
    $start.Environment['APPDATA'] = $profilePath
    $start.Environment['LOCALAPPDATA'] = $profilePath
    $data = Join-Path $profilePath 'Godot/app_userdata/Precision Arena'
    $start.Environment['PA_STARTUP_DATA_DIRECTORY'] = $data
    # Let Godot resolve user://. Only a log written under this launch's profile can pass.
    foreach ($arg in '--headless', '--quit-after', '120', '--log-file', 'user://logs/startup.log') {
        $start.ArgumentList.Add($arg)
    }
    $process = [Diagnostics.Process]::Start($start)
    try {
        if (-not $process.WaitForExit(60000)) {
            $process.Kill($true)
            $process.WaitForExit()
            throw 'Packaged game startup timed out after 60 s.'
        }
        $exitCode = $process.ExitCode
    }
    finally { $process.Dispose() }

    $privateLog = Join-Path $data 'logs/startup.log'
    if (-not (Test-Path -LiteralPath $privateLog -PathType Leaf)) {
        throw "Packaged game did not write a log under its isolated profile (exit $exitCode)."
    }
    $text = [IO.File]::ReadAllText($privateLog)
    [IO.File]::Copy($privateLog, $Log, $true)
    if ($exitCode -ne 0 -or $text -cnotmatch '(?m)^M2 OK(?::|\r?$)' -or $text -match 'SCRIPT ERROR|ERROR:') {
        throw "Packaged game failed startup (exit $exitCode). See $Log"
    }
    if ($Ranked -and $text -cnotmatch '(?m)^PA Ranked menu ready v1\r?$') {
        throw "Packaged game did not report Ranked menu readiness. See $Log"
    }
}
finally {
    if ([IO.Path]::GetDirectoryName($profilePath) -ne [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath())) {
        throw 'Refusing to remove a startup profile outside the temporary directory.'
    }
    Remove-Item -LiteralPath $profilePath -Recurse -Force
}
