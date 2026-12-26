# Exercise the actual Windows loader against locally built DLLs. No player files or Steam.
using namespace PrecisionArena.ClientCore
using namespace System.Security.Cryptography
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$native = Join-Path $root 'artifacts/spikes/step2/native'
& (Join-Path $PSScriptRoot 'build_policy.ps1') -OutputDirectory $native -TestFixtures
dotnet build (Join-Path $root 'shared/ClientCore') -c Release --nologo -v q
if ($LASTEXITCODE) { throw 'ClientCore build failed' }
Add-Type -Path (Join-Path $root 'shared/ClientCore/bin/Release/net10.0/PrecisionArena.ClientCore.dll')
$fixture = [IO.Directory]::CreateTempSubdirectory('pa-native-').FullName
$signer = [ECDsa]::Create([ECCurve+NamedCurves]::nistP256)
$trust = [PackageTrust]::new('fixture', 'loopback', [Convert]::ToBase64String($signer.ExportSubjectPublicKeyInfo()), '')
$library = Join-Path $fixture ([PackageManifest]::Library)
$policy = Join-Path $fixture ([PackageManifest]::Policy)

function Set-FixturePolicy([string]$File) {
    Copy-Item -LiteralPath (Join-Path $native $File) -Destination $policy -Force
    $bytes = [PackageManifest]::Create($trust, $fixture)
    [IO.File]::WriteAllBytes((Join-Path $fixture 'package.manifest'), $bytes)
    [IO.File]::WriteAllBytes((Join-Path $fixture 'package.sig'), $signer.SignData($bytes, [HashAlgorithmName]::SHA256))
}

function Confirm-Claim([string]$Claim, [string]$Recommendation, [string]$Reason = '') {
    $status = [PackageInspection]::Check($fixture, $trust, [Threading.CancellationToken]::None)
    if ($status.Claim -cne $Claim -or "$($status.Repair.Action)" -cne $Recommendation -or
        ($Reason -and "$($status.Repair.Reason)" -cne $Reason)) {
        throw "Expected $Claim $Recommendation $Reason, observed $status"
    }
    Write-Host "PASS $Claim $Recommendation $Reason"
}

try {
    [IO.Directory]::CreateDirectory($library) | Out-Null
    foreach ($name in [PackageManifest]::Paths($trust.Kind)) { [IO.File]::WriteAllText((Join-Path $fixture $name), $name) }
    [IO.File]::WriteAllText((Join-Path $fixture 'steam_appid.txt'), '480')
    Set-FixturePolicy 'wrong-version.dll'
    Confirm-Claim 'files_changed' ''
    Set-FixturePolicy 'error.dll'
    Confirm-Claim 'check_unavailable' ''
    Set-FixturePolicy 'pa_policy.dll'
    Confirm-Claim 'files_match' 'None'
    $sdk = Join-Path $fixture 'steam_api64.dll'
    [IO.File]::WriteAllText($sdk, 'changed')
    Confirm-Claim 'files_changed' 'RestoreRanked' 'Changed'
    $pack = Join-Path $fixture 'PrecisionArena.pck'
    [IO.File]::WriteAllText($pack, 'changed')
    Confirm-Claim 'files_changed' 'ExtractGame' 'Changed'
    [IO.File]::Delete((Join-Path $fixture 'HOW-TO-PLAYTEST.txt'))
    Confirm-Claim 'files_changed' 'ExtractGame' 'Missing'
    Copy-Item -LiteralPath (Join-Path $native 'error.dll') -Destination $policy -Force
    Confirm-Claim 'files_changed' ''
    [IO.File]::Delete($policy)
    Confirm-Claim 'files_changed' ''
    Copy-Item -LiteralPath (Join-Path $native 'pa_policy.dll') -Destination $policy
    [IO.File]::WriteAllText((Join-Path $fixture 'HOW-TO-PLAYTEST.txt'), 'HOW-TO-PLAYTEST.txt')
    [IO.File]::WriteAllText($sdk, 'steam_api64.dll')
    [IO.File]::WriteAllText($pack, 'PrecisionArena.pck')
    Confirm-Claim 'files_match' 'None'
    $moved = Join-Path $fixture 'moved'
    [IO.Directory]::Move($library, $moved)
    New-Item -ItemType Junction -Path $library -Target $moved | Out-Null
    try { Confirm-Claim 'check_unavailable' 'ExtractGame' 'Unreadable' }
    finally { [IO.Directory]::Delete($library) }
    [IO.Directory]::Move($moved, $library)
    Confirm-Claim 'files_match' 'None'
}
finally {
    $signer.Dispose()
    if ([IO.Path]::GetDirectoryName($fixture) -ne [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath())) {
        throw 'Unexpected temporary directory'
    }
    Remove-Item -LiteralPath $fixture -Recurse -Force
}
