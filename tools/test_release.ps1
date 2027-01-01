# Windows regression tests. All inputs, programs, profiles and outputs live in a disposable fixture.
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'Release checks require Windows PowerShell 5.1 and PowerShell 7 on Windows.' }
$legacy = Join-Path $env:WINDIR 'System32/WindowsPowerShell/v1.0/powershell.exe'
$temp = [IO.Directory]::CreateTempSubdirectory('pa-release-').FullName
$tools = Join-Path $temp 'tools'
$bin = Join-Path $temp 'bin'
$profileDir = Join-Path $temp 'operator'
$trace = Join-Path $temp 'launches.txt'
$build = '20261221T000000Z-abc1234'
$baseline = Join-Path $temp "artifacts/baselines/$build"
$zip = Join-Path $baseline "PrecisionArena-$build-win-x64-release.zip"

function Invoke-Fixture([string]$scriptName, [string]$scenario, [string[]]$options, [string]$failure) {
    $shell = $scriptName -eq 'check' ? $legacy : (Join-Path $PSHOME 'pwsh.exe')
    $start = [Diagnostics.ProcessStartInfo]::new($shell)
    $start.WorkingDirectory = $temp
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $start.RedirectStandardError = $true
    foreach ($arg in @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', "$tools/$scriptName.ps1") + $options) {
        $start.ArgumentList.Add($arg)
    }
    $null = $start.Environment.Remove('PSModulePath') # Let each shell resolve its own built-in modules.
    $start.Environment['PATH'] = "$bin;$PSHOME;$env:WINDIR\System32"
    $start.Environment['APPDATA'] = $start.Environment['LOCALAPPDATA'] = $profileDir
    $start.Environment['TEMP'] = $start.Environment['TMP'] = $temp
    $start.Environment['PRECISION_ARENA_STEAMWORKS'] = $bin
    $start.Environment['PRECISION_ARENA_GODOT'] = Join-Path $bin 'PrecisionArena.exe'
    $start.Environment['PA_FIXTURE'] = $scenario
    $start.Environment['PA_TRACE'] = $trace
    $p = [Diagnostics.Process]::Start($start)
    try {
        $stdout = $p.StandardOutput.ReadToEndAsync()
        $stderr = $p.StandardError.ReadToEndAsync()
        if (-not $p.WaitForExit(90000)) { $p.Kill($true); $p.WaitForExit(); throw "Timeout in $scenario" }
        $output = $stdout.Result + $stderr.Result
        if ($failure) {
            if (-not $p.ExitCode -or $output -notmatch $failure -or $output -match 'Now play visibly|PLAYTEST PASS') {
                throw "Expected $failure in $scenario, exit $($p.ExitCode). $output"
            }
        }
        elseif ($p.ExitCode) { throw "$scenario failed. $output" }
        elseif ($scriptName -eq 'package_playtest' -and $output -notmatch "PLAYTEST PASS $build") { throw $output }
        elseif ($scriptName -eq 'test_ranked_package' -and $output -notmatch "RANKED REHEARSAL PASS $build .*disposable copies only") { throw $output }
        if ($scriptName -eq 'check') {
            $rows = Get-Content -Raw -LiteralPath (Join-Path $temp 'evidence/check-results.txt')
            if ($failure -and $rows -notmatch $failure) { throw "Missing failure evidence. $rows" }
            if (-not $failure -and ($rows -notmatch 'E3 PASS' -or $rows -notmatch 'E6-headless PASS')) { throw $rows }
            if ($scenario -eq 'rehearsal' -and ($rows -notmatch 'E1 REHEARSAL' -or $output -match 'Now play visibly')) { throw $output }
            if ($scenario -eq 'clean' -and ($rows -notmatch 'E1 PASS' -or $output -notmatch 'Now play visibly')) { throw $output }
        }
    }
    finally { $p.Dispose() }
}

try {
    $data = Join-Path $profileDir 'Godot/app_userdata/Precision Arena'
    $sentinel = Join-Path $data 'settings.cfg'
    New-Item -ItemType Directory -Path $tools, $data, $baseline, "$bin/win64", "$temp/artifacts/windows-x64-debug" | Out-Null
    [IO.File]::WriteAllText($sentinel, '[unfinished section')
    foreach ($item in 'clean_machine_check.ps1', 'package_playtest.ps1', 'export_windows.ps1', 'release_source.ps1', 'test_ranked_package.ps1', 'playtest') {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot $item) -Destination $tools -Recurse
    }

    # A tiny console executable lets both shells exercise real process exit codes and log resolution.
    @'
Imports System
Imports System.IO
Module SyntheticGame
    Function Main(args As String()) As Integer
        Dim test = Environment.GetEnvironmentVariable("PA_FIXTURE")
        If args(0) = "-C" Then
            If args(2) = "rev-parse" Then
                Console.WriteLine("abc1234000000000000000000000000000000000")
                If test = "bad-head" Then Return 36
            ElseIf test = "git-failure" Then
                Return 37
            ElseIf Array.IndexOf(args, "--untracked-files=all") >= 0 Then
                Console.WriteLine("?? untracked.txt")
            End If
            Return 0
        End If
        Dim profile = Environment.GetEnvironmentVariable("APPDATA")
        Dim local = Environment.GetEnvironmentVariable("LOCALAPPDATA")
        File.AppendAllText(Environment.GetEnvironmentVariable("PA_TRACE"), profile & "|" & local & "|" & Environment.CurrentDirectory & vbLf)
        Dim log = args(Array.IndexOf(args, "--log-file") + 1)
        If log.StartsWith("user://") Then
            Dim data = Path.Combine(profile, "Godot\app_userdata\Precision Arena")
            If File.Exists(Path.Combine(data, "settings.cfg")) Then Return 20
            log = Path.Combine(data, log.Substring(7))
            Directory.CreateDirectory(Path.GetDirectoryName(log))
        End If
        Dim text = "M2 OK: synthetic" & vbCrLf
        If test = "ready" OrElse test = "engine-error" Then text &= "PA Ranked menu ready v1" & vbCrLf
        If test = "engine-error" Then text &= "ERROR: simulated failure" & vbCrLf
        If test = "near" Then text &= "PA Ranked menu ready v10" & vbCrLf
        If test <> "no-log" Then File.WriteAllText(log, text)
        If test = "E3" OrElse (test = "E6" AndAlso log.EndsWith("smoke-other-cwd.log")) Then Return 17
        Return 0
    End Function
End Module
'@ | Set-Content -LiteralPath "$temp/game.vb"
    & "$env:WINDIR/Microsoft.NET/Framework/v4.0.30319/vbc.exe" /nologo /optioninfer+ /target:exe "/out:$bin\PrecisionArena.exe" "$temp\game.vb"
    if ($LASTEXITCODE) { throw 'Could not compile the synthetic executable.' }
    $archive = [IO.Compression.ZipFile]::Open($zip, 'Create')
    try {
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, "$bin/PrecisionArena.exe", 'PrecisionArena.exe') | Out-Null
        $archive.CreateEntry('PrecisionArena.pck') | Out-Null
    }
    finally { $archive.Dispose() }
    $hash = (Get-FileHash -LiteralPath $zip).Hash

    # Give Windows PowerShell deterministic E1 answers and a fresh evidence destination.
    @'
function Get-CimInstance { [pscustomobject]@{ Caption = 'Fixture' } }
$root = Split-Path -Parent $PSScriptRoot
$env:PATH = "$env:WINDIR\System32"
$env:ProgramFiles = $root
if ($env:PA_FIXTURE -in 'developer', 'rehearsal') { $env:ProgramFiles = "$root/bin" }
& "$PSScriptRoot/clean_machine_check.ps1" -InputDir $args[0] -Target $args[1] -EvidenceDir "$root/evidence" -DeveloperRehearsal:($env:PA_FIXTURE -eq 'rehearsal')
exit $LASTEXITCODE
'@ | Set-Content -LiteralPath "$tools/check.ps1"
    New-Item -ItemType Directory -Path "$bin/dotnet" | Out-Null
    $target = Join-Path $temp 'Install folder'
    ('0' * 64) | Set-Content -LiteralPath "$zip.sha256"
    Invoke-Fixture check mismatch @($baseline, $target) 'E2 FAIL .*SHA-256 mismatch'
    "$hash  $([IO.Path]::GetFileName($zip))" | Set-Content -LiteralPath "$zip.sha256"
    Invoke-Fixture check developer @($baseline, $target) 'E1 FAIL'
    if ((Test-Path -LiteralPath $target) -or (Test-Path -LiteralPath $trace)) { throw 'Extracted or launched after a failed prerequisite.' }
    Invoke-Fixture check clean @($baseline, $target)
    'preserve' | Set-Content -LiteralPath "$target/unrelated.txt"
    Invoke-Fixture check rerun @($baseline, $target) 'E2 FAIL .*refusing to reuse'
    if ((Get-Content -LiteralPath "$target/unrelated.txt") -cne 'preserve' -or @(Get-Content -LiteralPath $trace).Count -ne 2) {
        throw 'Reused a populated target or launched on a failed check.'
    }
    Invoke-Fixture check rehearsal @($baseline, "$target dev")
    Invoke-Fixture check E3 @($baseline, "$target E3") 'E3 FAIL exit code 17'
    Invoke-Fixture check E6 @($baseline, "$target E6") 'E6-headless FAIL exit code 17'
    Write-Output 'PASS clean-machine checksum, fresh extraction, E1 policy, E3 and E6 exit codes'

    Copy-Item -LiteralPath "$bin/PrecisionArena.exe" -Destination "$bin/git.exe"
    'preserve' | Set-Content -LiteralPath "$temp/artifacts/windows-x64-debug/previous.txt"
    Invoke-Fixture export_windows git-failure @('-Configuration', 'Debug') 'Git status failed \(37\)'
    Invoke-Fixture export_windows bad-head @('-Configuration', 'Debug') 'Could not determine the Git commit'
    Invoke-Fixture package_playtest git-failure @() 'Git status failed \(37\)'
    Invoke-Fixture package_playtest untracked @() 'untracked changes'
    if ((Get-Content -LiteralPath "$temp/artifacts/windows-x64-debug/previous.txt") -cne 'preserve') { throw 'Failed status replaced the export.' }
    Write-Output 'PASS Git failure and explicit untracked files'

    # The fake SDK and DevTools only stand in for prerequisites. Check the publisher independently.
    'fake' | Set-Content -LiteralPath "$bin/win64/steam_api64.dll"
    @'
if ($args[0] -eq 'build') { exit 0 }
if ($args[1] -ne 'check-ranked-package') { exit 2 }
if ($env:PA_FIXTURE -eq 'wrong-endpoint') {
    $archive = [IO.Compression.ZipFile]::Open($args[2], 'Update')
    try {
        $file = $archive.GetEntry('ranked_server.json')
        $reader = [IO.StreamReader]::new($file.Open())
        try { $json = $reader.ReadToEnd().Replace('7443', '7444') } finally { $reader.Dispose() }
        $writer = [IO.StreamWriter]::new($file.Open())
        try { $writer.Write($json) } finally { $writer.Dispose() }
    }
    finally { $archive.Dispose() }
}
exit 0
'@ | Set-Content -LiteralPath "$bin/dotnet.ps1"
    $info = @{ config = 'release'; buildId = $build; dirty = $false; commit = 'abc1234' + ('0' * 33)
        zip = @{ file = [IO.Path]::GetFileName($zip); sha256 = $hash } }
    $info | ConvertTo-Json | Set-Content -LiteralPath "$baseline/windows-x64-release.build-info.json"
    @{ config = 'release'; buildId = $build; passed = $true } | ConvertTo-Json | Set-Content -LiteralPath "$baseline/windows-x64-release.check.json"
    $practice = @('-BuildId', $build)
    $ranked = $practice + @('-Ranked', '-ServerHost', '127.0.0.1', '-ServerPort', '7443', '-ServerPin', ('a' * 64))
    Invoke-Fixture package_playtest practice $practice
    $app, $local, $working = (Get-Content -LiteralPath $trace -Tail 1).Split('|')
    if ($app -ne $local -or $app -ne $working -or [IO.Path]::GetDirectoryName($app) -ne $temp -or
        (Test-Path -LiteralPath $app) -or [IO.File]::ReadAllText($sentinel) -cne '[unfinished section') { throw 'Startup profile was not isolated.' }
    $mode = Join-Path $temp 'artifacts/ranked-playtest'
    Invoke-Fixture package_playtest practice $ranked 'did not report Ranked menu readiness'
    Invoke-Fixture package_playtest near $ranked 'did not report Ranked menu readiness'
    Invoke-Fixture package_playtest engine-error $ranked 'failed startup'
    Invoke-Fixture package_playtest wrong-endpoint $ranked 'Packaged ranked endpoint or build ID differs from the request'
    if (Test-Path -LiteralPath "$mode/$build") { throw 'Published an incompatible Ranked package.' }
    Invoke-Fixture package_playtest ready $ranked
    $published = Join-Path $mode "$build/PrecisionArena-Ranked-Playtest-abc1234.zip"
    $before = (Get-FileHash -LiteralPath $published).Hash.ToLowerInvariant()
    Invoke-Fixture package_playtest no-log ($ranked + '-Force') 'did not write a log under its isolated profile'
    Write-Output 'PASS practice compatibility, isolated profile, exact Ranked readiness, endpoint and stale log rejection'

    . (Join-Path $tools 'playtest/PlaytestDirectories.ps1')
    # The pending directory vanished after validation. The second rename must fail and roll back.
    try {
        Publish-PlaytestDirectory $mode $build "$mode/missing" -Force
        throw 'Published from a missing directory.'
    }
    catch [IO.DirectoryNotFoundException] { }
    if ((Get-FileHash -LiteralPath $published).Hash -ne $before -or
        (Get-Content -LiteralPath "$published.sha256") -cne "$before  $([IO.Path]::GetFileName($published))") {
        throw 'Lost the previous archive or checksum during a failed replacement.'
    }
    $ranked[$ranked.IndexOf('7443')] = '7444'
    Invoke-Fixture package_playtest ready ($ranked + '-Force')
    $archive = [IO.Compression.ZipFile]::OpenRead($published)
    try {
        $reader = [IO.StreamReader]::new($archive.GetEntry('ranked_server.json').Open())
        try { $endpoint = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
        if ($endpoint.port -ne 7444) { throw 'Force left the old Ranked endpoint in place.' }
    }
    finally { $archive.Dispose() }
    Write-Output 'PASS last-good archive and checksum after rollback, then successful replacement'

    # The separate rehearsal copies these project inputs, but the fixture never builds real projects.
    New-Item -ItemType Directory -Path "$tools/DevTools", "$temp/shared/ClientCore", "$temp/shared/Protocol", "$temp/shared/Simulation" | Out-Null
    '{}' | Set-Content -LiteralPath "$temp/global.json"
    '<Project />' | Set-Content -LiteralPath "$temp/Directory.Build.props"
    $publishedHash = (Get-FileHash -LiteralPath $published).Hash
    Invoke-Fixture test_ranked_package ready ($practice + @('-ServerPin', ('a' * 64)))
    if ((Get-FileHash -LiteralPath $published).Hash -ne $publishedHash) { throw 'Rehearsal modified the published archive.' }
    Write-Output 'PASS disposable Ranked rehearsal leaves published kit unchanged'
}
finally {
    if ([IO.Path]::GetDirectoryName($temp) -ne [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath())) {
        throw 'Refusing to remove a fixture outside the temporary directory.'
    }
    Remove-Item -LiteralPath $temp -Recurse -Force
}
