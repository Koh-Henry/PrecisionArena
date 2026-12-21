Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# Makes a self-signed dev certificate for the ranked server and the pin the dev client checks it against.
$root = Split-Path -Parent $PSScriptRoot
$dir = Join-Path $root 'artifacts/dev-certificate'
New-Item -ItemType Directory -Force -Path $dir | Out-Null
$pfxPath = [System.IO.Path]::GetFullPath((Join-Path $dir 'ranked-dev.pfx'))
$pinPath = [System.IO.Path]::GetFullPath((Join-Path $dir 'pin.txt'))
$configPath = Join-Path $dir 'ranked_server.json'

$ecdsa = [System.Security.Cryptography.ECDsa]::Create([System.Security.Cryptography.ECCurve+NamedCurves]::nistP256)
try {
    $request = [System.Security.Cryptography.X509Certificates.CertificateRequest]::new(
        'CN=PrecisionArena dev',
        $ecdsa,
        [System.Security.Cryptography.HashAlgorithmName]::SHA256)
    $notBefore = [DateTimeOffset]::Now.AddDays(-1)
    $notAfter = $notBefore.AddDays(365)
    $cert = $request.CreateSelfSigned($notBefore, $notAfter)
    try {
        $pfxBytes = $cert.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Pfx)
        [System.IO.File]::WriteAllBytes($pfxPath, $pfxBytes)

        $pin = [Convert]::ToHexStringLower([System.Security.Cryptography.SHA256]::HashData($cert.PublicKey.ExportSubjectPublicKeyInfo()))
        [System.IO.File]::WriteAllText($pinPath, $pin)
        $config = [ordered]@{ host = '127.0.0.1'; port = 7443; pin = $pin; buildId = 'dev' }
        [System.IO.File]::WriteAllText($configPath, ($config | ConvertTo-Json))
    }
    finally {
        $cert.Dispose()
    }
}
finally {
    $ecdsa.Dispose()
}

Write-Output "Set the server's certificate with: `$env:Ranked__CertificatePath = '$pfxPath'"
