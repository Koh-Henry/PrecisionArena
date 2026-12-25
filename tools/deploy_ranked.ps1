[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('\A[0-9]{8}T[0-9]{6}Z-[0-9a-f]{7}\z', Options = 'None')][string]$BuildId,
    [switch]$PublishOnly,
    [switch]$Stage,
    [string]$SshTarget
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($PublishOnly.IsPresent -eq $Stage.IsPresent) { throw 'Select either -PublishOnly or -Stage.' }
if ($Stage) {
    if ($SshTarget -cnotmatch '\A(?:[A-Za-z_][A-Za-z0-9_.-]*@)?[A-Za-z0-9][A-Za-z0-9.-]*\z') {
        throw 'Provide an explicit SSH target as host or user@host.'
    }
}
elseif ($PSBoundParameters.ContainsKey('SshTarget')) { throw 'Use -SshTarget only with -Stage.' }
$root = Split-Path -Parent $PSScriptRoot

function Get-Sha256([string]$Path) {
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Assert-LocalDirectory([string]$Path) {
    $item = Get-Item -LiteralPath $Path -Force
    if (-not $item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Expected a local directory at $Path"
    }
}

function Assert-ValveFile([string]$Path, [string]$Pin) {
    $name = Split-Path -Leaf $Path
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw "Missing Valve native $name" }
    if ((Get-Sha256 $Path) -cne $Pin) { throw "Valve checksum mismatch for $name" }
}

# Inventory only regular files. A linux-x64 publish for this server has no subdirectories.
function Get-ReleaseManifest([string]$Payload) {
    Assert-LocalDirectory $Payload
    $runtime = '\A[A-Za-z0-9][A-Za-z0-9_.-]*\.(dll|so)\z'
    $content = 'PrecisionArena.Server', 'createdump', 'appsettings.json', 'PrecisionArena.Server.deps.json',
        'PrecisionArena.Server.runtimeconfig.json', 'PrecisionArena.Server.staticwebassets.endpoints.json'
    $files = foreach ($file in Get-ChildItem -LiteralPath $Payload -Force | Sort-Object Name -CaseSensitive -Culture en-US) {
        if ($file.PSIsContainer -or $file.LinkType -or $file.Name -in 'steamclient.so', 'steam_api64.dll' -or
            ($file.Name -cnotin $content -and $file.Name -cnotmatch $runtime)) {
            throw 'Unexpected path in ranked payload.'
        }
        [ordered]@{ path = $file.Name; sha256 = Get-Sha256 $file.FullName }
    }
    return [ordered]@{ buildId = $BuildId; commit = $commit; files = @($files) } | ConvertTo-Json -Depth 4
}

function Send-Release([string]$Directory) {
    $options = '-o', 'BatchMode=yes', '-o', 'StrictHostKeyChecking=yes', '-o', 'UpdateHostKeys=no', '-o', 'ConnectTimeout=15'
    $digest = Get-Sha256 (Join-Path $Directory 'release.json')
    $upload = ssh @options $SshTarget 'umask 077 && mktemp -d /opt/precisionarena/releases/.upload.XXXXXXXX'
    if ($LASTEXITCODE -ne 0 -or $upload -isnot [string] -or
        $upload -cnotmatch '\A/opt/precisionarena/releases/\.upload\.[A-Za-z0-9]{8}\z') {
        throw 'Could not obtain a private upload directory. Check the SSH host key and permissions.'
    }
    # Only send the new, checked publish. No ambient files from an existing release or the checkout.
    Push-Location -LiteralPath $Directory
    try {
        scp @options -r release.json payload "$($SshTarget):$upload/"
        if ($LASTEXITCODE -ne 0) { throw "Release copy failed. Inspect $upload on the host." }
    }
    finally { Pop-Location }
    $result = ssh @options $SshTarget "bash /opt/precisionarena/release.sh stage $BuildId $digest $upload"
    if ($LASTEXITCODE -ne 0 -or $result -isnot [string] -or $result -cne "STAGE PASS $BuildId $digest") {
        throw "Remote stage failed. Inspect $upload and the existing release."
    }
    Write-Host $result
}

$commit = git -C $root rev-parse HEAD
if ($LASTEXITCODE -ne 0 -or $commit -cnotmatch '\A[0-9a-f]{40}\z') { throw 'Cannot resolve the candidate commit.' }
$status = git -C $root status --porcelain --untracked-files=normal
if ($LASTEXITCODE -ne 0 -or $status) { throw 'Publish requires a clean working tree.' }

$artifacts = Join-Path $root 'artifacts'
$baseline = Join-Path $artifacts "baselines/$BuildId"
$infoPath = Join-Path $baseline 'windows-x64-release.build-info.json'
if (-not (Test-Path -LiteralPath $infoPath -PathType Leaf)) { throw "Missing preserved Windows release $BuildId" }
Assert-LocalDirectory $artifacts
Assert-LocalDirectory (Join-Path $artifacts 'baselines')
Assert-LocalDirectory $baseline
$info = Get-Content -LiteralPath $infoPath -Raw | ConvertFrom-Json
if ($BuildId -cne $info.buildId -or 'release' -cne $info.config) { throw 'Mismatched Windows release.' }
if ($info.dirty -isnot [bool] -or $info.dirty) { throw 'Cannot publish against a dirty export.' }
if ($info.commit -isnot [string] -or $info.commit -cne $commit -or -not $BuildId.EndsWith($commit.Substring(0, 7))) { throw 'Windows export commit mismatch.' }
$report = Get-Content -LiteralPath (Join-Path $baseline 'windows-x64-release.check.json') -Raw | ConvertFrom-Json
if ($report.passed -isnot [bool] -or -not $report.passed -or $BuildId -cne $report.buildId -or 'release' -cne $report.config) {
    throw 'Missing passing Windows export check.'
}
$zip = "PrecisionArena-$BuildId-win-x64-release.zip"
if ($zip -cne $info.zip.file -or (Get-Sha256 (Join-Path $baseline $zip)) -cne $info.zip.sha256) {
    throw 'Windows export checksum mismatch.'
}

# Steamworks SDK 1.65 redistributable_bin pins from docs/toolchain-manifest.md.
$linuxPin = 'eb2dd015b84177cf4f4326fe578aab375fd8931bbbd719c7492420d9777007fe'
$windowsPin = 'e6d9bafb9a41e42fba7b21553db49f8719027af3f0deb23ff86cfc44d60e776d'
if (-not $env:PRECISION_ARENA_STEAMWORKS) { throw 'Set PRECISION_ARENA_STEAMWORKS to the SDK redistributable_bin folder.' }
Assert-ValveFile (Join-Path $env:PRECISION_ARENA_STEAMWORKS 'linux64/libsteam_api.so') $linuxPin

$out = Join-Path $artifacts 'ranked-server'
[IO.Directory]::CreateDirectory($out) | Out-Null
Assert-LocalDirectory $out
$release = Join-Path $out $BuildId
$pending = Join-Path $out ([IO.Path]::GetRandomFileName())
$payload = Join-Path $pending 'payload'
New-Item -ItemType Directory -Path $pending | Out-Null
try {
    # Use committed inputs only. The Web SDK would otherwise pick up ignored local JSON and configuration.
    $scratch = [IO.Directory]::CreateTempSubdirectory('pa-build-').FullName
    try {
        $archive = Join-Path $scratch 'source.zip'
        git -C $root archive --format=zip --output=$archive $commit -- global.json Directory.Build.props server shared tools/steamworks
        if ($LASTEXITCODE -ne 0) { throw 'Could not isolate the release inputs.' }
        [IO.Compression.ZipFile]::ExtractToDirectory($archive, $scratch)
        Push-Location -LiteralPath $scratch
        try {
            $sdk = dotnet --version
            if ($LASTEXITCODE -ne 0 -or $sdk -cne $info.dotnetSdk) { throw 'Windows export SDK mismatch.' }
            # As in network_gate.ps1, isolate the RID restore from tracked lock files.
            $project = 'server/PrecisionArena.Server/PrecisionArena.Server.csproj'
            dotnet publish $project -c Release -r linux-x64 --self-contained -o $payload @(
                '-p:RestorePackagesWithLockFile=false'
                "-p:NuGetLockFilePath=$scratch/unused.lock.json"
                '-p:DebugType=None'
                '-p:DebugSymbols=false'
            )
            if ($LASTEXITCODE -ne 0) { throw "Linux publish failed ($LASTEXITCODE)." }
        }
        finally { Pop-Location }
    }
    finally { Remove-Item -LiteralPath $scratch -Recurse -Force }

    $windows = Join-Path $payload 'steam_api64.dll'
    if (Test-Path -LiteralPath $windows) {
        Assert-ValveFile $windows $windowsPin
        Remove-Item -LiteralPath $windows
    }
    Assert-ValveFile (Join-Path $payload 'libsteam_api.so') $linuxPin
    foreach ($file in 'PrecisionArena.Server', 'PrecisionArena.Server.dll', 'appsettings.json', 'libcoreclr.so', 'Steamworks.NET.dll', 'libe_sqlite3.so') {
        if (-not (Test-Path -LiteralPath (Join-Path $payload $file) -PathType Leaf)) { throw "Missing published dependency $file" }
    }
    $manifest = Get-ReleaseManifest $payload
    [IO.File]::WriteAllText((Join-Path $pending 'release.json'), $manifest)
    $exists = Test-Path -LiteralPath $release
    if ($exists) {
        # Compare against the new build even if someone changed both a file and the old inventory.
        Assert-LocalDirectory $release
        $existing = Get-Item -LiteralPath (Join-Path $release 'release.json') -Force
        if ($existing.LinkType -or @(Get-ChildItem -LiteralPath $release -Force).Count -ne 2 -or
            (Get-Sha256 $existing.FullName) -cne (Get-Sha256 (Join-Path $pending 'release.json')) -or
            (Get-ReleaseManifest (Join-Path $release 'payload')) -cne $manifest) {
            throw "Conflicting release for $BuildId. Preserve it and investigate."
        }
    }
    if ($Stage) { Send-Release $pending }
    if (-not $exists) { [IO.Directory]::Move($pending, $release) }
}
finally {
    if (Test-Path -LiteralPath $pending) { Remove-Item -LiteralPath $pending -Recurse -Force }
}
Write-Host "PUBLISH PASS $BuildId $release"
