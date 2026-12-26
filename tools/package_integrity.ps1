# Research only. The private key lives for one build and never crosses a process boundary.
[CmdletBinding()]
param(
    [ValidateSet('ReviewA', 'ReviewB', 'Cost')][string]$Study,
    [switch]$Ranked, [switch]$Hosted,
    [string]$ServerHost, [int]$ServerPort, [string]$ServerPin
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'playtest/RankedEndpoint.ps1')
$kind = $Hosted ? 'hosted' : ($Ranked ? 'loopback' : 'offline')
$endpoint = ''
if ($Ranked) {
    if (!$ServerHost -or $ServerPort -lt 1 -or $ServerPort -gt 65535 -or $ServerPin -cnotmatch '\A[0-9a-f]{64}\z') {
        throw 'Specify a host, port and certificate pin for Ranked.'
    }
    $config = @{ host = $ServerHost; port = $ServerPort; pin = $ServerPin; buildId = 'pending' }
    Assert-RankedEndpoint $config $ServerHost $ServerPort $ServerPin 'pending' -Hosted:$Hosted
    if (!$Hosted -and $ServerHost -notin '127.0.0.1', 'localhost') { throw 'Use -Hosted for a remote endpoint.' }
    $endpoint = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::ASCII.GetBytes("$ServerHost|$ServerPort|$ServerPin"))).ToLowerInvariant()
}
elseif ($Hosted -or $ServerHost -or $ServerPin -or $ServerPort) { throw 'An endpoint requires -Ranked.' }

$signer = [Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve+NamedCurves]::nistP256)
try {
    $public = [Convert]::ToBase64String($signer.ExportSubjectPublicKeyInfo())
    $export = @{ Configuration = 'Release'; NativeAot = $true; Preserve = $true
        IntegrityKind = $kind; PublicKey = $public; EndpointDigest = $endpoint }
    if ($Study) {
        $export.Study = $Study
        $PSBoundParameters.Remove('Study') | Out-Null
    }
    & (Join-Path $PSScriptRoot 'export_windows.ps1') @export
    if ($LASTEXITCODE) { throw 'Signed research export failed.' }
    $info = Get-Content -LiteralPath (Join-Path $root 'artifacts/windows-x64-nativeaot.build-info.json') -Raw | ConvertFrom-Json
    & (Join-Path $PSScriptRoot 'package_playtest.ps1') -ResearchKey $signer -BuildId $info.buildId @PSBoundParameters
    if ($LASTEXITCODE) { throw 'Signed research packaging failed.' }
}
finally { $signer.Dispose() }
