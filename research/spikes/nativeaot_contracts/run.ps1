[CmdletBinding()]
param()
# No game launch, Steam connection or player data. The fixture exchange runs outside the solution.
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../../..')).Path
$fixtures = Join-Path $root 'tests/fixtures/golden_rounds'
$run = Join-Path $root ('artifacts/spikes/nativeaot-contracts/' + [datetime]::UtcNow.ToString('yyyyMMddTHHmmssZ'))
New-Item -ItemType Directory -Path $run | Out-Null
$oldPath = $env:PATH
try {
    . (Join-Path $root 'tools/nativeaot_export.ps1')
    $env:PATH = "$(Get-NativeToolPath);$oldPath"
    dotnet build $PSScriptRoot -c Release --nologo
    if ($LASTEXITCODE) { throw 'Ordinary build failed' }
    $managed = Join-Path $PSScriptRoot 'bin/Release/net10.0/Contracts.dll'
    dotnet $managed ordinary $fixtures - "$run/ordinary"
    if ($LASTEXITCODE) { throw 'Ordinary control failed' }

    dotnet publish $PSScriptRoot -c Release -r win-x64 -p:ContractNativeAot=true -o "$run/publish" --nologo
    if ($LASTEXITCODE) { throw 'Native publish failed' }
    & "$run/publish/Contracts.exe" nativeaot $fixtures "$run/ordinary" "$run/native"
    if ($LASTEXITCODE) { throw 'Native fixture check failed' }
    dotnet $managed ordinary $fixtures "$run/native" "$run/rollback"
    if ($LASTEXITCODE) { throw 'Ordinary rollback failed' }
    Write-Output "Verified exchange in $run"
}
finally {
    $env:PATH = $oldPath
}
