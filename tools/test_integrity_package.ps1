# Damage a disposable copy of a locally built signed archive and check the actual game's menu report.
[CmdletBinding()]
param([Parameter(Mandatory)][ValidatePattern('\A[0-9]{8}T[0-9]{6}Z-[0-9a-f]{7}\z')][string]$BuildId)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$baseline = Join-Path $root "artifacts/baselines/$BuildId"
$info = Get-Content (Join-Path $baseline 'windows-x64-release.build-info.json') -Raw | ConvertFrom-Json
$mode = switch -CaseSensitive ($info.integrity.kind) {
    'offline' { 'playtest' }
    'loopback' { 'ranked-playtest' }
    'hosted' { 'hosted-playtest' }
    default { throw 'Expected a signed research package.' }
}
$ranked = $mode -ne 'playtest'
if ($ranked) {
    . (Join-Path $PSScriptRoot 'playtest/PackagePrerequisites.ps1')
    $null = Get-RankedSteamLibrary
}
$archives = @(Get-ChildItem -LiteralPath (Join-Path $root "artifacts/$mode/$BuildId") -File -Filter '*.zip')
if ($archives.Count -ne 1) { throw 'Expected exactly one archive.' }
$archive = $archives[0].FullName
$before = (Get-FileHash -LiteralPath $archive).Hash
$checksumBefore = (Get-FileHash -LiteralPath "$archive.sha256").Hash
if (($before.ToLowerInvariant() + '  ' + $archives[0].Name) -cne [IO.File]::ReadAllText("$archive.sha256").Trim()) {
    throw 'Archive checksum differs.'
}
$devtools = Join-Path $PSScriptRoot 'DevTools/bin/Release/net10.0/PrecisionArena.DevTools.dll'
$copy = [IO.Directory]::CreateTempSubdirectory('pa-signed-').FullName
$log = Join-Path $root "artifacts/logs/integrity-$BuildId.log"
function Confirm-Startup([string]$Claim, [string]$Action) {
    $requireRanked = $ranked -and $Claim -eq 'files_match'
    & (Join-Path $PSScriptRoot 'playtest/Test-GameStartup.ps1') -Game (Join-Path $copy 'PrecisionArena.exe') -Log $log -ExpectedClaim $Claim -Ranked:$requireRanked
    if (!(Select-String -LiteralPath $log -Quiet -SimpleMatch ", $Action)")) { throw "Missing recommendation $Action" }
}
function Test-ChangedCopy([string]$Path, [string]$Claim, [string]$Action, [switch]$Missing) {
    $pathInCopy = Join-Path $copy $Path
    $original = [IO.File]::ReadAllBytes($pathInCopy)
    try {
        if ($Missing) { [IO.File]::Delete($pathInCopy) }
        else { [IO.File]::WriteAllText($pathInCopy, 'changed') }
        Confirm-Startup $Claim $Action
    }
    finally { [IO.File]::WriteAllBytes($pathInCopy, $original) }
}
try {
    $export = Join-Path $baseline "PrecisionArena-$BuildId-win-x64-release.zip"
    if ((Get-FileHash $export).Hash -ne $info.zip.sha256) { throw 'Changed export' }
    $options = @('--baseline', $export, '--build-id', $BuildId, '--kind', $info.integrity.kind,
        '--public-key', $info.integrity.publicKey, '--policy-sha256', $info.integrity.policySha256)
    if ($ranked) {
        $zip = [IO.Compression.ZipFile]::OpenRead($archive)
        try {
            $config = $zip.GetEntry('ranked_server.json')
            if ($config.Length -gt 4096) { throw 'Oversized config' }
            $reader = [IO.StreamReader]::new($config.Open())
            try { $endpoint = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
            $text = "$($endpoint.host)|$($endpoint.port)|$($endpoint.pin)"
            if ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::ASCII.GetBytes($text))) -ne $info.integrity.endpointDigest) {
                throw 'Unapproved endpoint'
            }
            $options += @('--host', $endpoint.host, '--port', $endpoint.port, '--pin', $endpoint.pin)
        }
        finally { $zip.Dispose() }
    }
    dotnet $devtools check-ranked-package $archive @options
    if ($LASTEXITCODE) { throw 'Archive validation failed.' }

    # A subsequent process no longer holds the original key. Even -Force must leave this archive intact.
    $selection = @{ BuildId = $BuildId; Force = $true }
    if ($ranked) {
        $selection += @{ Ranked = $true; Hosted = $mode -eq 'hosted-playtest'
            ServerHost = $endpoint.host; ServerPort = $endpoint.port; ServerPin = $endpoint.pin }
    }
    $other = [Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve+NamedCurves]::nistP256)
    try {
        & (Join-Path $PSScriptRoot 'package_playtest.ps1') @selection -ResearchKey $other
        $rebuildCode = $LASTEXITCODE
    }
    finally {
        $other.Dispose()
        if ((Get-FileHash -LiteralPath $archive).Hash -ne $before -or
            (Get-FileHash -LiteralPath "$archive.sha256").Hash -ne $checksumBefore) {
            throw 'Failed rebuild did not preserve the original archive and checksum.'
        }
    }
    if ($rebuildCode -ne 3) { throw "Expected rejection of the replacement signer (exit 3), got exit $rebuildCode." }
    Write-Host 'REBUILD REJECTION PASS'
    Expand-Archive -LiteralPath $archive -DestinationPath $copy
    Test-ChangedCopy 'package.sig' 'check_unavailable' 'no policy'
    Test-ChangedCopy 'pa_policy.dll' 'files_changed' 'no policy' -Missing
    Test-ChangedCopy 'pa_policy.dll' 'files_changed' 'no policy'
    Test-ChangedCopy 'THIRD-PARTY-NOTICES.txt' 'files_changed' 'ExtractGame'
    if ($ranked) { Test-ChangedCopy 'ranked_server.json' 'files_changed' 'RestoreRanked' }
    Confirm-Startup 'files_match' 'None'
    if ((Get-FileHash -LiteralPath $archive).Hash -ne $before) { throw 'Good archive changed.' }
    Write-Host "RECOVERY PASS $BuildId"
}
finally {
    if ([IO.Path]::GetDirectoryName($copy) -ne [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath())) {
        throw 'Unexpected temporary directory'
    }
    Remove-Item -LiteralPath $copy -Recurse -Force
}
