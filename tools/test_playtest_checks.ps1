# Windows offline regression tests. Use only a synthetic executable, SDK, baseline and output directories.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'The Windows startup fixture requires Windows.' }

function Assert-Refused([scriptblock]$Run, [string]$Reason) {
    try { & $Run }
    catch {
        if ($_.Exception.Message -notmatch $Reason) { throw }
        return
    }
    throw "Expected refusal matching '$Reason'."
}

$temp = [IO.Directory]::CreateTempSubdirectory('pa-playtest-checks-').FullName
$tools = Join-Path $temp 'tools'
$id = '20261221T000000Z-abc1234'
$pin = 'a' * 64
$baseline = Join-Path $temp "artifacts/baselines/$id"
$source = Join-Path $temp 'game'
$menu = Join-Path $temp 'menu.txt'
$sdk = Join-Path $temp 'sdk'
$operator = Join-Path $temp 'operator'
$sentinel = Join-Path $operator 'Godot/app_userdata/Precision Arena/settings.cfg'
$saved = @{}
foreach ($key in 'PRECISION_ARENA_STEAMWORKS', 'APPDATA', 'LOCALAPPDATA', 'PA_FIXTURE_MENU') {
    $saved[$key] = [Environment]::GetEnvironmentVariable($key)
}
try {
    New-Item -ItemType Directory -Path $tools, $source, "$sdk/win64", "$baseline/symbols/policy", (Split-Path $sentinel) | Out-Null
    Copy-Item -LiteralPath "$PSScriptRoot/playtest" -Destination $tools -Recurse
    Copy-Item -LiteralPath "$PSScriptRoot/package_playtest.ps1", "$PSScriptRoot/test_integrity_package.ps1" -Destination $tools
    . "$tools/playtest/PackagePrerequisites.ps1"
    . "$tools/playtest/PlaytestOutput.ps1"
    . "$tools/playtest/RankedEndpoint.ps1"

    # Model a user with status.showUntrackedFiles=no and an empty stdout on failure.
    function git {
        $global:LASTEXITCODE = 0
        if ($args[2] -eq 'rev-parse') {
            if ($gitCase -eq 'bad-head') { $global:LASTEXITCODE = 128 }
            return 'abc1234' + '0' * 33
        }
        if ($args[2] -ne 'status') { throw 'Unexpected Git command.' }
        if ($gitCase -eq 'failed') { $global:LASTEXITCODE = 128 }
        if ($gitCase -eq 'untracked' -and $args -contains '--untracked-files=normal') { '?? new-file' }
    }
    $gitCase = 'clean'
    if ((Get-ReleaseSource $temp).Dirty) { throw 'Clean tree was marked dirty.' }
    $gitCase = 'untracked'
    if (!(Get-ReleaseSource $temp).Dirty) { throw 'An untracked file was ignored.' }
    $gitCase = 'bad-head'
    Assert-Refused { Get-ReleaseSource $temp } 'source commit'
    $gitCase = 'failed'
    Assert-Refused { Get-ReleaseSource $temp } 'source tree'
    Assert-HostedAddress 'arena.example.test'
    foreach ($hostName in 'LOCALHOST', 'game.localhost.', '127.1.2.3', '0.0.0.0', '::1', '::', '*', '+') {
        Assert-Refused { Assert-HostedAddress $hostName } 'Hosted Ranked'
    }

    # This child runs under the real startup helper. Only touch the isolated profile after checking all paths.
    @'
using System;
using System.IO;
class Fixture {
    static int Main(string[] args) {
        var profile = Environment.CurrentDirectory;
        var data = Path.Combine(profile, @"Godot\app_userdata\Precision Arena");
        if (!Path.GetFileName(profile).StartsWith("pa-startup-") ||
            Environment.GetEnvironmentVariable("APPDATA") != profile ||
            Environment.GetEnvironmentVariable("LOCALAPPDATA") != profile ||
            Environment.GetEnvironmentVariable("PA_STARTUP_DATA_DIRECTORY") != data) return 10;
        var history = Path.Combine(data, "practice_history_v1.json");
        if (!File.ReadAllText(history).Contains("\"roundId\": 51")) return 11;
        File.WriteAllText(Path.Combine(data, "settings.cfg"), "synthetic defaults");
        var menu = File.ReadAllText(Environment.GetEnvironmentVariable("PA_FIXTURE_MENU"));
        if (menu.Contains("rewrite")) File.WriteAllText(history, File.ReadAllText(history), System.Text.Encoding.UTF8);
        File.WriteAllText(args[Array.IndexOf(args, "--log-file") + 1], menu);
        return menu.Contains("nonzero") ? 12 : 0;
    }
}
'@ | Set-Content -LiteralPath "$temp/Fixture.cs"
    $game = Join-Path $source 'PrecisionArena.exe'
    & "$env:WINDIR/Microsoft.NET/Framework64/v4.0.30319/csc.exe" /nologo "/out:$game" (Join-Path $temp 'Fixture.cs')
    if ($LASTEXITCODE) { throw 'Could not compile the synthetic startup fixture.' }
    $env:APPDATA = $env:LOCALAPPDATA = $operator
    $env:PA_FIXTURE_MENU = $menu
    $env:PRECISION_ARENA_STEAMWORKS = $sdk
    [IO.File]::WriteAllText($sentinel, '[malformed')
    $startup = @{ Game = $game; Log = "$temp/startup.log" }
    $helper = "$tools/playtest/Test-GameStartup.ps1"
    $markers = @('M2 OK: fixture', 'Protection: unprotected (none)')
    $practice = $markers + 'PA menu history v1 count=1'
    $ready = 'PA Ranked menu ready v1'
    $practice | Set-Content -LiteralPath $menu
    $lock = [IO.File]::Open($sentinel, 'Open', 'Read', 'None')
    try { & $helper @startup }
    finally { $lock.Dispose() }
    if ([IO.File]::ReadAllText($sentinel) -cne '[malformed') { throw 'Operator settings changed.' }
    foreach ($lines in @($markers, ($markers + 'PA menu history v1 count=0'), ($practice + 'rewrite'))) {
        $lines | Set-Content -LiteralPath $menu
        Assert-Refused { & $helper @startup } 'one v1 History entry'
    }
    foreach ($wrong in 'PA ranked menu ready v1', 'PA Ranked menu ready v10', "prefix $ready", "PA Rank$([char]0xad)ed menu ready v1") {
        $practice + $wrong | Set-Content -LiteralPath $menu
        Assert-Refused { & $helper @startup -Ranked } 'Missing PA Ranked'
    }
    $practice + $ready + 'SCRIPT ERROR: fixture' | Set-Content -LiteralPath $menu
    Assert-Refused { & $helper @startup -Ranked } 'failed normal startup'
    $practice + $ready + 'nonzero' | Set-Content -LiteralPath $menu
    Assert-Refused { & $helper @startup -Ranked } 'startup exited 12'
    $practice + $ready | Set-Content -LiteralPath $menu
    Assert-Refused { & $helper @startup -ExpectedClaim files_match } 'Expected files_match'
    $signed = @('M2 OK: fixture', 'Protection: initializing (signed)', 'PA menu history v1 count=1')
    $signed + 'Package check: files_changed (changed, RestoreRanked)' | Set-Content -LiteralPath $menu
    & $helper @startup -ExpectedClaim files_changed
    $signed + 'Package check: files_match (complete, None)' + $ready | Set-Content -LiteralPath $menu
    & $helper @startup -ExpectedClaim files_match -Ranked

    # DevTools' own tests cover actual digest and signature checks. Record the packaging CLI arguments here.
    $checkedArchives = [Collections.Generic.List[string]]::new()
    function dotnet {
        $global:LASTEXITCODE = 0
        if ($args[0] -eq 'build') { return }
        $options = @{}
        for ($i = 3; $i -lt $args.Count; $i += 2) { $options[$args[$i]] = $args[$i + 1] }
        if ($args[1] -ne 'check-ranked-package' -or $options['--build-id'] -cne $id -or
            $options['--host'] -cne '127.0.0.1' -or $options['--port'] -ne 7443 -or $options['--pin'] -cne $pin) {
            throw "Unexpected DevTools request $args"
        }
        $checkedArchives.Add($args[2])
    }
    [IO.File]::WriteAllText("$sdk/win64/steam_api64.dll", 'fixture')
    [IO.File]::WriteAllText("$source/PrecisionArena.pck", 'fixture')
    $zipName = "PrecisionArena-$id-win-x64-release.zip"
    [IO.Compression.ZipFile]::CreateFromDirectory($source, "$baseline/$zipName")
    $info = @{ buildId = $id; commit = 'abc1234' + '0' * 33; dirty = $false; config = 'release'
        zip = @{ file = $zipName; sha256 = (Get-FileHash "$baseline/$zipName").Hash } }
    $infoPath = "$baseline/windows-x64-release.build-info.json"
    $info | ConvertTo-Json | Set-Content -LiteralPath $infoPath
    @{ passed = $true; buildId = $id; config = 'release' } | ConvertTo-Json | Set-Content -LiteralPath "$baseline/windows-x64-release.check.json"
    $package = "$tools/package_playtest.ps1"
    $ranked = @{ BuildId = $id; Ranked = $true; ServerHost = '127.0.0.1'; ServerPort = 7443; ServerPin = $pin }
    $mode = Join-Path $temp 'artifacts/ranked-playtest'
    $archive = Join-Path $mode "$id/PrecisionArena-Ranked-Playtest-abc1234.zip"
    $practice | Set-Content -LiteralPath $menu
    & $package -BuildId $id 6>$null
    if (!(Test-Path -LiteralPath "$temp/artifacts/playtest/$id/PrecisionArena-Playtest-abc1234.zip")) { throw 'Practice packaging failed.' }
    Assert-Refused { & $package @ranked } 'Missing PA Ranked'
    if (Test-Path -LiteralPath "$mode/$id") { throw 'Published a practice-only Ranked package.' }
    $practice + $ready | Set-Content -LiteralPath $menu
    & $package @ranked 6>$null
    if ($checkedArchives.Count -ne 2) { throw 'Expected an archive check for each Ranked attempt.' }
    $hash = (Get-FileHash -LiteralPath $archive).Hash
    $checksum = (Get-FileHash -LiteralPath "$archive.sha256").Hash

    # The pending directory vanished. The second move must fail and restore both files.
    try {
        Publish-PlaytestDirectory $mode $id "$mode/absent" -Force
        throw 'Published a missing directory.'
    }
    catch [IO.DirectoryNotFoundException] {}
    if ((Get-FileHash -LiteralPath $archive).Hash -ne $hash -or (Get-FileHash -LiteralPath "$archive.sha256").Hash -ne $checksum) {
        throw 'Rollback lost the previous package.'
    }

    # Unrelated prerequisites must fail the rehearsal even with an untouched archive.
    $policy = "$baseline/symbols/policy/pa_policy.dll"
    [IO.File]::WriteAllText($policy, 'fixture')
    $info.profile = 'nativeaot'
    $first = [Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve+NamedCurves]::nistP256)
    try { $publicKey = [Convert]::ToBase64String($first.ExportSubjectPublicKeyInfo()) }
    finally { $first.Dispose() }
    $info.integrity = @{ kind = 'loopback'; publicKey = $publicKey; policySha256 = (Get-FileHash $policy).Hash.ToLowerInvariant()
        endpointDigest = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::ASCII.GetBytes("127.0.0.1|7443|$pin"))).ToLowerInvariant() }
    $info | ConvertTo-Json | Set-Content -LiteralPath $infoPath
    @{ passed = $true; buildId = $id; config = 'nativeaot' } | ConvertTo-Json | Set-Content -LiteralPath "$baseline/windows-x64-release.check.json"
    $rehearse = "$tools/test_integrity_package.ps1"
    $env:PRECISION_ARENA_STEAMWORKS = $null
    Assert-Refused { & $rehearse -BuildId $id } 'PRECISION_ARENA_STEAMWORKS'
    $env:PRECISION_ARENA_STEAMWORKS = $sdk
    $stderr = [Console]::Error
    $expectedErrors = [IO.StringWriter]::new()
    try {
        [Console]::SetError($expectedErrors)
        $notices = "$tools/playtest/THIRD-PARTY-NOTICES.txt"
        Move-Item -LiteralPath $notices -Destination "$notices.aside"
        Assert-Refused { & $rehearse -BuildId $id } 'got exit 2'
        Move-Item -LiteralPath "$notices.aside" -Destination $notices
        # Stop at recovery. The placeholder ZIP deliberately contains no signed files or policy to load.
        function Expand-Archive { throw 'Reached recovery after signer rejection.' }
        Assert-Refused { & $rehearse -BuildId $id 6>$null } 'Reached recovery after signer rejection'
        if ($expectedErrors.ToString() -notmatch 'the signer differs') { throw 'Signer rejection was skipped.' }
    }
    finally {
        [Console]::SetError($stderr)
        $expectedErrors.Dispose()
    }
    # A refusal alone is insufficient if either output changed. Replace only the fixture's packaging script.
    @'
[IO.File]::AppendAllText($damageTarget, '!')
exit 3
'@ | Set-Content -LiteralPath $package
    foreach ($damageTarget in $archive, "$archive.sha256") {
        $original = [IO.File]::ReadAllBytes($damageTarget)
        try { Assert-Refused { & $rehearse -BuildId $id } 'did not preserve the original archive and checksum' }
        finally { [IO.File]::WriteAllBytes($damageTarget, $original) }
    }
    Write-Host 'PLAYTEST CHECKS PASS'
}
finally {
    foreach ($key in $saved.Keys) { [Environment]::SetEnvironmentVariable($key, $saved[$key]) }
    if ([IO.Path]::GetDirectoryName($temp) -ne [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath())) {
        throw 'Refusing to remove a fixture outside the temporary directory.'
    }
    Remove-Item -LiteralPath $temp -Recurse -Force
}
