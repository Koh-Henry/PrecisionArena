# Defaults to offline preflight. Only -Run starts the game and owns the desktop.
[CmdletBinding(DefaultParameterSetName = 'Check')]
param(
    [Parameter(Mandatory)][string]$CertificateDirectory,
    [Parameter(Mandatory)][string]$Source,
    [Parameter(ParameterSetName = 'Check')][switch]$PlanOnly,
    [Parameter(Mandatory, ParameterSetName = 'Play')][switch]$Run
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/../../..").Path
$step = Join-Path $root 'artifacts/spikes/step3'
$cert = (Resolve-Path -LiteralPath (Join-Path $CertificateDirectory 'ranked-dev.pfx')).Path
$pin = (Get-Content -LiteralPath (Join-Path $CertificateDirectory 'pin.txt') -Raw).Trim()
$identity = [System.Security.Cryptography.X509Certificates.X509CertificateLoader]::LoadPkcs12FromFile(
    $cert, '', [System.Security.Cryptography.X509Certificates.X509KeyStorageFlags]::EphemeralKeySet)
try {
    $hash = [Convert]::ToHexStringLower([System.Security.Cryptography.SHA256]::HashData($identity.PublicKey.ExportSubjectPublicKeyInfo()))
    if (!$identity.HasPrivateKey -or $hash -cne $pin -or $identity.NotBefore -gt (Get-Date) -or
        $identity.NotAfter -lt (Get-Date).AddHours(2)) { throw 'Check the loopback certificate and its public pin.' }
}
finally { $identity.Dispose() }
$out = Join-Path $step ("foreground-" + [datetime]::UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'"))
$command = @('-B', "$PSScriptRoot/cost.py", 'foreground', $Source, $out, '--certificate', $cert)
if ($Run) {
    if (Get-Process -Name PrecisionArena, PrecisionArena.Server -ErrorAction SilentlyContinue) {
        throw 'Another Precision Arena game or server is running.'
    }
    if (!(Get-Process -Name steam -ErrorAction SilentlyContinue)) { throw 'Sign into the test Steam client before this run.' }
    Write-Host "Writing fresh results under $out"
}
else { $command += '--plan-only' }
& python @command
if ($LASTEXITCODE) { throw 'Preflight or run failed. Preserve any partial results.' }
if ($Run) {
    & python -B "$PSScriptRoot/report.py" foreground $out
    if ($LASTEXITCODE) { throw 'Results failed validation.' }
    Write-Host "Full results in $out/baseline.md and $out/summary.json"
}
