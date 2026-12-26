[CmdletBinding()]
param(
    # Package an existing preserved release build (artifacts/baselines/<BuildId>). Omit to export a fresh one from the current commit.
    [string]$BuildId,
    [switch]$Ranked,
    [switch]$Hosted,
    [string]$ServerHost,
    [int]$ServerPort,
    [string]$ServerPin,
    # Only the in-process research runner supplies the transient signer. Never accepts a key file or secret string.
    [Security.Cryptography.ECDsa]$ResearchKey,
    # Replace only the selected mode's package for the same build.
    [switch]$Force
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$templates = Join-Path $PSScriptRoot 'playtest'
. (Join-Path $templates 'RankedEndpoint.ps1')

# Deepest path a tester gets after Explorer's "Extract All" into Downloads, assuming a 20-character Windows user name.
# Windows' usual limit is 260; staying at or under 220 leaves room for longer user names and OneDrive folders.
$maxExtractedPath = 220

function Fail([string]$message, [int]$code = 1) {
    [Console]::Error.WriteLine("PLAYTEST FAIL: $message")
    exit $code
}

# Keep every directory from the workspace down to a replacement target local and unambiguous.
function Get-PlaytestDirectory([string]$parent, [string]$name) {
    $path = [IO.Path]::GetFullPath((Join-Path $parent $name))
    if ([IO.Path]::GetDirectoryName($path) -ne $parent) { Fail "invalid output directory $path" 2 }
    if (Test-Path -LiteralPath $path) {
        $item = Get-Item -LiteralPath $path -Force
        if (-not $item.PSIsContainer -or $item.Name -cne $name -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            Fail "expected a local directory at $path" 2
        }
    }
    return $path
}

# Converts a template to Windows line endings (UTF-8, no BOM) and fills its {{TOKENS}}.
function Write-WindowsText([string]$source, [string]$destination, [hashtable]$tokens = @{}) {
    $text = Get-Content -LiteralPath $source -Raw
    foreach ($key in $tokens.Keys) {
        $text = $text.Replace($key, $tokens[$key])
    }

    if ($text -match '\{\{[A-Z_]+\}\}') { Fail "$(Split-Path -Leaf $source) still has an unfilled $($Matches[0]) token" }
    [IO.File]::WriteAllText($destination, ($text -replace "`r?`n", "`r`n"), [Text.UTF8Encoding]::new($false))
}

if ($Hosted -and -not $Ranked) { Fail '-Hosted requires -Ranked' 2 }
$notices = Join-Path $templates 'THIRD-PARTY-NOTICES.txt'
if (-not (Test-Path -LiteralPath $notices -PathType Leaf)) { Fail "missing $notices; every package ships the third-party notices" 2 }
$artifacts = Get-PlaytestDirectory $root 'artifacts'
$logs = Get-PlaytestDirectory $artifacts 'logs'
New-Item -ItemType Directory -Force -Path $logs | Out-Null
if ($Ranked) {
    if (-not $ServerHost -or -not $ServerPort -or -not $ServerPin) {
        Fail '-Ranked requires -ServerHost, -ServerPort and -ServerPin' 2
    }
    if (-not $env:PRECISION_ARENA_STEAMWORKS) { Fail 'set PRECISION_ARENA_STEAMWORKS to the SDK redistributable_bin folder' 2 }
    $native = Join-Path $env:PRECISION_ARENA_STEAMWORKS 'win64/steam_api64.dll'
    if (-not (Test-Path -LiteralPath $native -PathType Leaf)) { Fail "missing $native from PRECISION_ARENA_STEAMWORKS" 2 }
}
elseif ($PSBoundParameters.ContainsKey('ServerHost') -or $PSBoundParameters.ContainsKey('ServerPort') -or $PSBoundParameters.ContainsKey('ServerPin')) {
    Fail 'a server endpoint requires -Ranked' 2
}

# 1. The build: a fresh release export of the current commit, or an existing preserved one.
if (-not $PSBoundParameters.ContainsKey('BuildId')) {
    if (git -C $root status --porcelain) { Fail 'the working tree has uncommitted or untracked changes; commit them first, or pass -BuildId of an existing build' 2 }
    & pwsh -NoProfile -File (Join-Path $PSScriptRoot 'export_windows.ps1') -Configuration Release -Preserve
    if ($LASTEXITCODE -ne 0) { Fail "the release export failed ($LASTEXITCODE)" }
    $BuildId = (Get-Content -LiteralPath (Join-Path $artifacts 'windows-x64-release.build-info.json') -Raw | ConvertFrom-Json).buildId
}

if ($BuildId -cnotmatch '\A[A-Za-z0-9][A-Za-z0-9_-]{0,63}\z') { Fail 'BuildId must name a single preserved baseline' 2 }
$baseline = Get-PlaytestDirectory (Get-PlaytestDirectory $artifacts 'baselines') $BuildId
$infoPath = Join-Path $baseline 'windows-x64-release.build-info.json'
if (-not (Test-Path -LiteralPath $infoPath)) { Fail "no preserved release build '$BuildId' (expected $infoPath); create one with: pwsh tools/export_windows.ps1 -Configuration Release -Preserve" 2 }
$info = Get-Content -LiteralPath $infoPath -Raw | ConvertFrom-Json
if ($info.config -ne 'release' -or $info.buildId -cne $BuildId -or $info.commit -cnotmatch '\A[0-9a-f]{40}\z') { Fail "invalid release build info for $BuildId" 2 }
if ($info.dirty -isnot [bool] -or $info.dirty) { Fail "build $BuildId was exported with uncommitted changes, so feedback couldn't be matched to a commit" 2 }
$signed = $null -ne $info.integrity
if ($info.study -and ($Hosted -or $info.study -cnotin 'Cost','ReviewA','ReviewB' -or
        ($Ranked -and ($info.study -cne 'Cost' -or $ServerHost -cne '127.0.0.1' -or $ServerPort -ne 7443)))) {
    Fail 'internal study copies only support offline review or loopback cost measurement' 2
}
if ($signed -ne ($null -ne $ResearchKey)) { Fail 'signed baselines require their original research signer and cannot be packaged as unsigned' 2 }
if ($signed) {
    $kind = $Hosted ? 'hosted' : ($Ranked ? 'loopback' : 'offline')
    $public = [Convert]::ToBase64String($ResearchKey.ExportSubjectPublicKeyInfo())
    $endpointDigest = if ($Ranked) {
        [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::ASCII.GetBytes("$ServerHost|$ServerPort|$ServerPin"))).ToLowerInvariant()
    } else { '' }
    $policy = Join-Path $baseline 'symbols/policy/pa_policy.dll'
    if ($info.profile -cne 'nativeaot' -or $info.integrity.publicKey -cne $public -or $info.integrity.kind -cne $kind -or
        $info.integrity.endpointDigest -cne $endpointDigest -or
        $info.integrity.policySha256 -cne (Get-FileHash -LiteralPath $policy).Hash.ToLowerInvariant()) {
        Fail 'the signer, package kind, endpoint or native policy differs from the preserved build' 2
    }
}
$check = Get-Content -LiteralPath (Join-Path $baseline 'windows-x64-release.check.json') -Raw | ConvertFrom-Json
$profileName = $info.profile ?? 'release'
if ($profileName -cnotin 'release', 'nativeaot' -or $check.passed -isnot [bool] -or -not $check.passed -or $check.buildId -cne $BuildId -or $check.config -cne $profileName) {
    Fail "build $BuildId has no passing release export check" 2
}
if ($info.zip.file -cne "PrecisionArena-$BuildId-win-x64-release.zip") { Fail "build $BuildId has no matching export zip" 2 }
$exportZip = Join-Path $baseline $info.zip.file
if ((Get-FileHash -LiteralPath $exportZip -Algorithm SHA256).Hash.ToLowerInvariant() -ne $info.zip.sha256) { Fail "$($info.zip.file) doesn't match the SHA-256 in its build info" }

# 2. Stage the package. The game files go at the zip's root: "Extract All" already creates a folder named after the zip,
#    and an extra folder inside it pushed a tester's paths past Windows' limit ("Windows cannot access the specified device, path, or file").
$short = $info.commit.Substring(0, 7)
if ($Hosted) {
    $mode = 'hosted-playtest'
    $name = "PrecisionArena-Hosted-$short"
}
elseif ($Ranked) {
    $mode = 'ranked-playtest'
    $name = "PrecisionArena-Ranked-Playtest-$short"
}
else {
    $mode = 'playtest'
    $name = "PrecisionArena-Playtest-$short"
}
if ($info.study) {
    $mode = "internal-$mode"
    $name = "INTERNAL-$name"
}
$modeRoot = Get-PlaytestDirectory $artifacts $mode
$outDir = Get-PlaytestDirectory $modeRoot $BuildId
if ((Test-Path -LiteralPath $outDir) -and -not $Force) {
    Fail "a package for $BuildId already exists in $outDir; pass -Force to replace it" 2
}

if ($Ranked -or $signed) {
    dotnet build (Join-Path $PSScriptRoot 'DevTools/PrecisionArena.DevTools.csproj') --configuration Release --nologo -v q
    if ($LASTEXITCODE -ne 0) { Fail 'DevTools build failed' 2 }
    $devtools = Join-Path $PSScriptRoot 'DevTools/bin/Release/net10.0/PrecisionArena.DevTools.dll'
}

# Keep an existing package until its replacement has passed every check.
$pending = Get-PlaytestDirectory $modeRoot ([IO.Path]::GetRandomFileName())
New-Item -ItemType Directory -Path $pending | Out-Null
try {
    $stage = Join-Path $pending $name
    $zip = Join-Path $pending "$name.zip"
    Expand-Archive -LiteralPath $exportZip -DestinationPath $stage
    $guide = 'This practice package works offline. Choose Start practice. Ranked is unavailable.'
    if ($Ranked) {
        Copy-Item -LiteralPath $native -Destination (Join-Path $stage 'steam_api64.dll')
        [IO.File]::WriteAllText((Join-Path $stage 'steam_appid.txt'), '480')
        $config = [ordered]@{ host = $ServerHost; port = $ServerPort; pin = $ServerPin; buildId = $BuildId }
        [IO.File]::WriteAllText((Join-Path $stage 'ranked_server.json'), ($config | ConvertTo-Json))
        if ($Hosted) {
            $guide = @"
HOSTED RANKED PLAYTEST
Keep this build private. Other players can see your standings. The host
retains Steam IDs, results and replays. Practice scores stay on your PC.

1. In PowerShell, open the folder containing the zip and run
   Get-FileHash .\$name.zip -Algorithm SHA256
   Check the hash against the organizer's SHA-256. Stop if they differ.
2. Use Extract All and keep the files together. Sign in to Steam, then
   launch PrecisionArena.exe from the extracted folder.
3. Choose Ranked, then Play Ranked Chaos. You can play at any time.
   Wait for the official result and return to the lobby.
4. Select Refresh to see your best and global rank. Compare the Top 100
   with Friends, which shows your Steam friends at their global ranks.
"@
        }
        else {
            $guide = @'
LOCAL RANKED PLAYTEST
Sign in to Steam and start the matching server. Choose Ranked, then play
Chaos. Ranked uses fixed rules. Wait for the official result and check your
best on the board. Practice still works offline and keeps separate scores.
Keep this build private. Leave the three files for Steam and the server
beside PrecisionArena.exe.
'@
        }
    }
    Write-WindowsText (Join-Path $templates 'HOW-TO-PLAYTEST.txt') (Join-Path $stage 'HOW-TO-PLAYTEST.txt') @{
        '{{BUILD_ID}}' = $BuildId
        '{{PACKAGE_GUIDE}}' = $guide
    }
    Write-WindowsText (Join-Path $templates 'Run with diagnostics.bat') (Join-Path $stage 'Run with diagnostics.bat')
    Write-WindowsText $notices (Join-Path $stage 'THIRD-PARTY-NOTICES.txt')
    if ($signed) {
        Copy-Item -LiteralPath $policy -Destination (Join-Path $stage 'pa_policy.dll')
        $identity = @('--build-id', $BuildId, '--kind', $kind, '--public-key', $public)
        dotnet $devtools package-manifest $stage @identity
        if ($LASTEXITCODE) { Fail 'could not inventory the signed package' }
        $manifest = [IO.File]::ReadAllBytes((Join-Path $stage 'package.manifest'))
        $signature = $ResearchKey.SignData($manifest, [Security.Cryptography.HashAlgorithmName]::SHA256,
            [Security.Cryptography.DSASignatureFormat]::IeeeP1363FixedFieldConcatenation)
        [IO.File]::WriteAllBytes((Join-Path $stage 'package.sig'), $signature)
    }
    [IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)

    # 3. Check the finished archive, including the native digest, before running the game.
    if ($Ranked -or $signed) {
        $options = @('--build-id', $BuildId)
        if ($signed) { $options = $identity + @('--policy-sha256', $info.integrity.policySha256) }
        if ($Ranked) { $options += @('--host', $ServerHost, '--port', $ServerPort, '--pin', $ServerPin) }
        dotnet $devtools check-ranked-package $zip --baseline $exportZip @options
        if ($LASTEXITCODE -ne 0) { Fail 'archive validation failed' }
    }
    $archive = [IO.Compression.ZipFile]::OpenRead($zip)
    try {
        $entries = @($archive.Entries | ForEach-Object { $_.FullName })
        if ($Ranked) {
            $reader = [IO.StreamReader]::new($archive.GetEntry('ranked_server.json').Open())
            try { $endpoint = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
            try { Assert-RankedEndpoint $endpoint $ServerHost $ServerPort $ServerPin $BuildId -Hosted:$Hosted }
            catch { Fail $_.Exception.Message }
        }
    }
    finally { $archive.Dispose() }

    foreach ($required in 'PrecisionArena.exe', 'PrecisionArena.pck', 'HOW-TO-PLAYTEST.txt', 'Run with diagnostics.bat', 'THIRD-PARTY-NOTICES.txt') {
        if ($entries -cnotcontains $required) { Fail "$required is not at the root of the zip" }
    }
    $deepest = $entries | Sort-Object Length -Descending | Select-Object -First 1
    $extracted = "C:\Users\$('x' * 20)\Downloads\$name\$deepest"
    if ($extracted.Length -gt $maxExtractedPath) { Fail "after Extract All the deepest path is $($extracted.Length) characters (limit $maxExtractedPath): $deepest" }

    $launchLog = Join-Path $logs "$mode-launch.log"
    $expected = $signed ? 'files_match' : 'none'
    & (Join-Path $templates 'Test-GameStartup.ps1') -Game (Join-Path $stage 'PrecisionArena.exe') -Log $launchLog -ExpectedClaim $expected

    # 4. Record the checksum and publish only to the selected local folder.
    $sha = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText("$zip.sha256", "$sha  $name.zip`n")
    $outDir = Get-PlaytestDirectory $modeRoot $BuildId
    $previous = $null
    if ($Force -and (Test-Path -LiteralPath $outDir)) {
        $previous = Get-PlaytestDirectory $modeRoot ([IO.Path]::GetRandomFileName())
        [IO.Directory]::Move($outDir, $previous)
    }
    try { [IO.Directory]::Move($pending, $outDir) }
    catch {
        if ($previous) { [IO.Directory]::Move($previous, $outDir) }
        throw
    }
    if ($previous) { Remove-Item -LiteralPath $previous -Recurse -Force }
}
finally {
    if (Test-Path -LiteralPath $pending) { Remove-Item -LiteralPath $pending -Recurse -Force }
}

$zip = Join-Path $outDir "$name.zip"
$stage = Join-Path $outDir $name
Write-Host "PLAYTEST PASS $BuildId"
Write-Host "  zip:      $zip"
Write-Host "  bytes:    $((Get-Item -LiteralPath $zip).Length)"
Write-Host "  sha256:   $sha"
Write-Host "  deepest path after Extract All: $($extracted.Length) characters"
Write-Host "  unzipped copy for a local try: $stage"
