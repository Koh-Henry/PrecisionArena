[CmdletBinding()]
param([Parameter(Mandatory)][string]$BuildId)
$ErrorActionPreference = 'Stop'
if ($BuildId -cnotmatch '\A[0-9]{8}T[0-9]{6}Z-[0-9a-f]{7}\z') { throw 'Expected a clean preserved BuildId.' }
$root = Split-Path -Parent $PSScriptRoot
$script = Join-Path $PSScriptRoot 'deploy_ranked.ps1'
if (-not (Test-Path -LiteralPath $script -PathType Leaf)) { throw 'Missing tools/deploy_ranked.ps1' }
$commit = git -C $root rev-parse HEAD
if ($LASTEXITCODE) { throw 'Cannot resolve the candidate commit.' }
$source = Join-Path $root "artifacts/baselines/$BuildId"
$temp = [IO.Directory]::CreateTempSubdirectory('pa-deploy-').FullName
$fixture = Join-Path $temp 'repo'
$baseline = Join-Path $fixture "artifacts/baselines/$BuildId"
$release = Join-Path $fixture "artifacts/ranked-server/$BuildId"
$manifestPath = Join-Path $release 'release.json'
$native = Join-Path $temp 'sdk/linux64/libsteam_api.so'
$sdk = $env:PRECISION_ARENA_STEAMWORKS

function Invoke-Publish([string]$ExpectFailure) {
    $output = & pwsh -NoProfile -File (Join-Path $temp 'offline.ps1') -BuildId $BuildId -PublishOnly 2>&1 | Out-String
    $status = $LASTEXITCODE
    if (Test-Path -LiteralPath (Join-Path $temp 'remote-call')) { throw 'Unexpected network deployment.' }
    if ($ExpectFailure) {
        if ($status -eq 0 -or $output -notmatch $ExpectFailure) { throw "Expected '$ExpectFailure', got $output" }
    }
    elseif ($status -ne 0 -or $output -notmatch "PUBLISH PASS $BuildId") { throw "Publish failed ($status) $output" }
}

function Invoke-Stage([string]$ExpectedCalls, [string]$Failure, [string]$FakeFailure, [string]$Target = 'operator@ranked.example') {
    $calls = Join-Path $temp 'calls'
    [IO.File]::WriteAllText($calls, '')
    $output = & pwsh -NoProfile -File (Join-Path $temp 'offline.ps1') -BuildId $BuildId -Stage -SshTarget $Target -FakeFailure $FakeFailure 2>&1 | Out-String
    $status = $LASTEXITCODE
    if ([IO.File]::ReadAllText($calls) -cne $ExpectedCalls) { throw "Unexpected remote commands. $output" }
    if ($Failure) {
        if ($status -eq 0 -or $output -notmatch $Failure) { throw "Expected '$Failure', got $output" }
    }
    elseif ($status -ne 0 -or $output -notmatch "STAGE PASS $BuildId") { throw "Stage failed ($status) $output" }
}

function Assert-Release {
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    if ($manifest.commit -cne $commit -or $manifest.buildId -cne $BuildId) { throw 'Mismatched release.' }
    $payload = Join-Path $release 'payload'
    $files = @(Get-ChildItem -LiteralPath $payload -Recurse -File -Force)
    if ($manifest.files.Count -ne $files.Count) { throw 'Wrong inventory size.' }
    foreach ($file in $files) {
        $name = [IO.Path]::GetRelativePath($payload, $file.FullName).Replace('\', '/')
        $entry = @($manifest.files.Where({ $_.path -ceq $name }))
        if ($entry.Count -ne 1 -or $entry[0].sha256 -cne (Get-FileHash -LiteralPath $file.FullName).Hash.ToLowerInvariant()) {
            throw "Invalid inventory entry for $name."
        }
    }
    foreach ($required in 'PrecisionArena.Server', 'PrecisionArena.Server.dll', 'libcoreclr.so', 'Steamworks.NET.dll', 'libe_sqlite3.so', 'libsteam_api.so') {
        if ($manifest.files.path -cnotcontains $required) { throw "Missing $required." }
    }
    if ($manifest.files.path -match 'steam_api64\.dll|steamclient\.so|local\.json|\.pfx$|\.sqlite$') { throw 'Unexpected file in Linux publish.' }
    if ((Get-FileHash -LiteralPath (Join-Path $payload 'libsteam_api.so')).Hash -ne (Get-FileHash -LiteralPath $native).Hash) {
        throw 'Wrong Valve native in publish.'
    }
}

try {
    # All failures exercise a private clone. No preserved export, SDK file or previous publish is edited.
    $bundle = Join-Path $temp 'source.bundle'
    git -C $root bundle create $bundle HEAD
    if ($LASTEXITCODE) { throw 'Cannot capture the local candidate.' }
    git -c advice.detachedHead=false clone --quiet -- $bundle $fixture
    if ($LASTEXITCODE) { throw 'Local fixture clone failed.' }
    # Run the command under test from an ignored sibling of tools, leaving tracked inputs pristine.
    New-Item -ItemType Directory -Path $baseline | Out-Null
    Copy-Item -LiteralPath $script -Destination (Join-Path $fixture 'artifacts')
    @'
param([string]$BuildId, [switch]$PublishOnly, [switch]$Stage, [string]$SshTarget, [string]$FakeFailure)
$ErrorActionPreference = 'Stop'
function Stop-RemoteCall {
    [IO.File]::WriteAllText((Join-Path $PSScriptRoot 'remote-call'), 'unexpected')
    throw 'Unexpected remote call.'
}
foreach ($name in 'ssh', 'scp', 'sftp', 'ssh.exe', 'scp.exe', 'sftp.exe') {
    Set-Alias -Name $name -Value Stop-RemoteCall
}
$upload = '/opt/precisionarena/releases/.upload.abcdefgh'
function Invoke-FakeTransfer {
    $op = $MyInvocation.InvocationName
    $line = $args -join ' '
    if ($line -notmatch '-o StrictHostKeyChecking=yes' -or $line -notmatch '-o BatchMode=yes') {
        throw 'Host key checking or batch mode missing.'
    }
    $calls = Join-Path $PSScriptRoot 'calls'
    $global:LASTEXITCODE = 0
    if ($op -eq 'ssh' -and $line.EndsWith('operator@ranked.example umask 077 && mktemp -d /opt/precisionarena/releases/.upload.XXXXXXXX')) {
        [IO.File]::AppendAllText($calls, 'prepare ')
        if ($FakeFailure -eq 'host') { $global:LASTEXITCODE = 255 }
        if ($FakeFailure -eq 'path') { return "$upload/../other" }
        return $upload
    }
    if ($op -eq 'scp' -and $line.EndsWith("-r release.json payload operator@ranked.example:$upload/")) {
        [IO.File]::AppendAllText($calls, 'copy ')
        if ($FakeFailure -eq 'copy') { $global:LASTEXITCODE = 1; return }
        $manifest = Get-Content -LiteralPath release.json -Raw | ConvertFrom-Json
        if ($manifest.buildId -cne $BuildId -or $manifest.files.Count -ne @(Get-ChildItem -LiteralPath payload -Force).Count) {
            throw 'Unexpected copy source.'
        }
        foreach ($file in $manifest.files) {
            if ($file.sha256 -cne (Get-FileHash -LiteralPath "payload/$($file.path)").Hash.ToLowerInvariant()) {
                throw 'Copy source differs from release.'
            }
        }
        $global:expectedDigest = (Get-FileHash -LiteralPath release.json).Hash.ToLowerInvariant()
        return
    }
    if ($op -eq 'ssh' -and $line.EndsWith("operator@ranked.example bash /opt/precisionarena/release.sh stage $BuildId $global:expectedDigest $upload")) {
        [IO.File]::AppendAllText($calls, 'stage')
        if ($FakeFailure -eq 'stage') { $global:LASTEXITCODE = 1; return }
        return "STAGE PASS $BuildId $global:expectedDigest"
    }
    Stop-RemoteCall
}
if ($Stage) {
    Set-Alias -Name ssh -Value Invoke-FakeTransfer
    Set-Alias -Name scp -Value Invoke-FakeTransfer
}
$null = $PSBoundParameters.Remove('FakeFailure')
& (Join-Path $PSScriptRoot 'repo/artifacts/deploy_ranked.ps1') @PSBoundParameters
'@ | Set-Content -LiteralPath (Join-Path $temp 'offline.ps1')

    Invoke-Stage '' 'SSH target' '' '-invalid'
    Invoke-Stage '' 'SSH target' '' 'operator@ranked.example;echo'
    Invoke-Stage '' 'SSH target' '' ''
    Invoke-Publish 'missing preserved'
    New-Item -ItemType Directory -Path (Split-Path -Parent $native) | Out-Null
    $infoPath = Join-Path $baseline 'windows-x64-release.build-info.json'
    $reportPath = Join-Path $baseline 'windows-x64-release.check.json'
    $zip = "PrecisionArena-$BuildId-win-x64-release.zip"
    foreach ($file in $zip, 'windows-x64-release.build-info.json', 'windows-x64-release.check.json') {
        Copy-Item -LiteralPath (Join-Path $source $file) -Destination $baseline
    }
    $info = Get-Content -LiteralPath $infoPath -Raw | ConvertFrom-Json
    $info.dirty = $true
    $info | ConvertTo-Json | Set-Content -LiteralPath $infoPath
    Invoke-Publish 'dirty export'
    $info.dirty = $false
    $info.commit = $commit.Substring(0, 39) + ($commit.EndsWith('a') ? 'b' : 'a')
    $info | ConvertTo-Json | Set-Content -LiteralPath $infoPath
    Invoke-Publish 'commit mismatch'
    Copy-Item -LiteralPath (Join-Path $source 'windows-x64-release.build-info.json') -Destination $infoPath
    $check = Get-Content -LiteralPath $reportPath -Raw | ConvertFrom-Json
    $check.passed = $false
    $check | ConvertTo-Json | Set-Content -LiteralPath $reportPath
    Invoke-Publish 'export check'
    Copy-Item -LiteralPath (Join-Path $source 'windows-x64-release.check.json') -Destination $reportPath
    Add-Content -LiteralPath (Join-Path $baseline $zip) -Value 'changed'
    Invoke-Publish 'export checksum'
    Copy-Item -LiteralPath (Join-Path $source $zip) -Destination $baseline
    $dirty = Join-Path $fixture 'untracked.txt'
    Set-Content -LiteralPath $dirty -Value 'uncommitted'
    Invoke-Publish 'clean working tree'
    Remove-Item -LiteralPath $dirty

    $env:PRECISION_ARENA_STEAMWORKS = Join-Path $temp 'sdk'
    Invoke-Publish 'missing.*libsteam_api'
    Set-Content -LiteralPath $native -Value 'changed'
    Invoke-Publish 'checksum.*libsteam_api'
    Copy-Item -LiteralPath (Join-Path $sdk 'linux64/libsteam_api.so') -Destination $native
    New-Item -ItemType Directory -Path (Join-Path $temp 'sdk/win64') | Out-Null
    Copy-Item -LiteralPath (Join-Path $sdk 'win64/steam_api64.dll') -Destination (Join-Path $temp 'sdk/win64')
    if (Test-Path -LiteralPath $release) { throw 'Invalid input left a release.' }

    # Web SDK includes JSON by default. Ignored local files must stay on this machine.
    Add-Content -LiteralPath (Join-Path $fixture '.git/info/exclude') -Value '/server/PrecisionArena.Server/local.json'
    Set-Content -LiteralPath (Join-Path $fixture 'server/PrecisionArena.Server/local.json') -Value '{}'
    Invoke-Publish
    Assert-Release
    $before = (Get-FileHash -LiteralPath $manifestPath).Hash
    Invoke-Publish
    Assert-Release
    if ($before -ne (Get-FileHash -LiteralPath $manifestPath).Hash) { throw 'Repeated publish changed release.' }
    Invoke-Stage 'prepare ' 'private upload' 'host'
    Invoke-Stage 'prepare ' 'private upload' 'path'
    Invoke-Stage 'prepare copy ' 'copy failed' 'copy'
    Invoke-Stage 'prepare copy stage' 'stage failed' 'stage'
    Invoke-Stage 'prepare copy stage'
    Assert-Release
    $damaged = Join-Path $release 'payload/PrecisionArena.Server.dll'
    Add-Content -LiteralPath $damaged -Value 'changed'
    $hash = (Get-FileHash -LiteralPath $damaged).Hash
    Invoke-Publish 'conflicting release'
    Invoke-Stage '' 'conflicting release'
    if ($hash -ne (Get-FileHash -LiteralPath $damaged).Hash) { throw 'Damaged release was overwritten.' }
    # Editing the manifest to agree with different bytes under the same ID is still a conflict.
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    $manifest.files.Where({ $_.path -ceq 'PrecisionArena.Server.dll' })[0].sha256 = $hash.ToLowerInvariant()
    [IO.File]::WriteAllText($manifestPath, ($manifest | ConvertTo-Json -Depth 4))
    Invoke-Publish 'conflicting release'
    $status = git -C $fixture status --porcelain
    if ($LASTEXITCODE -or $status) { throw "Publish modified tracked inputs or lock files $status" }
    Write-Host "DEPLOY TEST PASS $BuildId (offline, matching inventory, repeated publish, simulated SSH staging, all refusals)"
}
finally {
    $env:PRECISION_ARENA_STEAMWORKS = $sdk
    Remove-Item -LiteralPath $temp -Recurse -Force
}
