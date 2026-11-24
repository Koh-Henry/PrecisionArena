[CmdletBinding()]
param(
    # The build ID of a release export made with -Zip or -Preserve.
    [Parameter(Mandatory)][string]$BuildId
)
# Prepares artifacts/clean-machine/<buildId>/: input/ (the zip, its .sha256 and check.ps1), evidence/, and sandbox.wsb,
# which maps input read-only at C:\PA-Input and evidence writable at C:\PA-Evidence with networking off.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'
if ($BuildId -notmatch '^\d{8}T\d{6}Z-[0-9a-f]{7}(-dirty)?$') { [Console]::Error.WriteLine("not a build ID: $BuildId"); exit 2 }
$name = "PrecisionArena-$BuildId-win-x64-release.zip"
$zip = @((Join-Path $artifacts $name), (Join-Path $artifacts "baselines/$BuildId/$name")) | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (-not $zip) { [Console]::Error.WriteLine("no $name under artifacts/ or artifacts/baselines/$BuildId/; export with -Zip first"); exit 2 }

$folder = Join-Path $artifacts "clean-machine/$BuildId"
$inputDir = Join-Path $folder 'input'
$evidence = Join-Path $folder 'evidence'
New-Item -ItemType Directory -Force -Path $inputDir, $evidence | Out-Null
Copy-Item -LiteralPath $zip -Destination $inputDir -Force
$hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -LiteralPath (Join-Path $inputDir "$name.sha256") -Value "$hash  $name" -Encoding ascii
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'clean_machine_check.ps1') -Destination (Join-Path $inputDir 'check.ps1') -Force

$escape = [Security.SecurityElement]
$wsb = @"
<Configuration>
  <Networking>Disable</Networking>
  <MappedFolders>
    <MappedFolder>
      <HostFolder>$($escape::Escape([IO.Path]::GetFullPath($inputDir)))</HostFolder>
      <SandboxFolder>C:\PA-Input</SandboxFolder>
      <ReadOnly>true</ReadOnly>
    </MappedFolder>
    <MappedFolder>
      <HostFolder>$($escape::Escape([IO.Path]::GetFullPath($evidence)))</HostFolder>
      <SandboxFolder>C:\PA-Evidence</SandboxFolder>
      <ReadOnly>false</ReadOnly>
    </MappedFolder>
  </MappedFolders>
  <LogonCommand>
    <Command>powershell.exe -NoProfile -ExecutionPolicy Bypass -Command "Start-Process powershell.exe -ArgumentList '-NoExit','-NoProfile','-ExecutionPolicy','Bypass','-File','C:\PA-Input\check.ps1'"</Command>
  </LogonCommand>
</Configuration>
"@
$wsbPath = Join-Path $folder 'sandbox.wsb'
Set-Content -LiteralPath $wsbPath -Value $wsb -Encoding utf8NoBOM
Write-Output "Prepared $folder"
Write-Output "Open $wsbPath (Windows Sandbox). For a VM or another PC, copy input\ there and run check.ps1 with -InputDir and -EvidenceDir."
