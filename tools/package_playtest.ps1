[CmdletBinding()]
param(
    # Package an existing preserved release build (artifacts/baselines/<BuildId>). Omit to export a fresh one from the current commit.
    [string]$BuildId,
    # Replace an existing package for the same build.
    [switch]$Force
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'
$templates = Join-Path $PSScriptRoot 'playtest'
$logs = Join-Path $artifacts 'logs'
New-Item -ItemType Directory -Force -Path $logs | Out-Null

# Deepest path a tester gets after Explorer's "Extract All" into Downloads, assuming a 20-character Windows user name.
# Windows' usual limit is 260; staying at or under 220 leaves room for longer user names and OneDrive folders.
$maxExtractedPath = 220

function Fail([string]$message, [int]$code = 1) {
    [Console]::Error.WriteLine("PLAYTEST FAIL: $message")
    exit $code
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

# 1. The build: a fresh release export of the current commit, or an existing preserved one.
if (-not $BuildId) {
    if (git -C $root status --porcelain) { Fail 'the working tree has uncommitted or untracked changes; commit them first, or pass -BuildId of an existing build' 2 }
    & pwsh -NoProfile -File (Join-Path $PSScriptRoot 'export_windows.ps1') -Configuration Release -Preserve
    if ($LASTEXITCODE -ne 0) { Fail "the release export failed ($LASTEXITCODE)" }
    $BuildId = (Get-Content -LiteralPath (Join-Path $artifacts 'windows-x64-release.build-info.json') -Raw | ConvertFrom-Json).buildId
}

$baseline = Join-Path $artifacts "baselines/$BuildId"
$infoPath = Join-Path $baseline 'windows-x64-release.build-info.json'
if (-not (Test-Path -LiteralPath $infoPath)) { Fail "no preserved release build '$BuildId' (expected $infoPath); create one with: pwsh tools/export_windows.ps1 -Configuration Release -Preserve" 2 }
$info = Get-Content -LiteralPath $infoPath -Raw | ConvertFrom-Json
if ($info.config -ne 'release') { Fail "build $BuildId is not a release build" 2 }
if ($info.dirty) { Fail "build $BuildId was exported with uncommitted changes, so feedback couldn't be matched to a commit" 2 }
if (-not $info.zip) { Fail "build $BuildId has no zip" 2 }
$exportZip = Join-Path $baseline $info.zip.file
if ((Get-FileHash -LiteralPath $exportZip -Algorithm SHA256).Hash.ToLowerInvariant() -ne $info.zip.sha256) { Fail "$($info.zip.file) doesn't match the SHA-256 in its build info" }

# 2. Stage the package. The game files go at the zip's root: "Extract All" already creates a folder named after the zip,
#    and an extra folder inside it pushed a tester's paths past Windows' limit ("Windows cannot access the specified device, path, or file").
$name = "PrecisionArena-Playtest-$($info.commit.Substring(0, 7))"
$outDir = Join-Path $artifacts "playtest/$BuildId"
$stage = Join-Path $outDir $name
$zip = Join-Path $outDir "$name.zip"
if (Test-Path -LiteralPath $outDir) {
    if (-not $Force) { Fail "a package for $BuildId already exists in $outDir; pass -Force to replace it" 2 }
    Remove-Item -LiteralPath $outDir -Recurse -Force
}

New-Item -ItemType Directory -Force -Path $stage | Out-Null
Expand-Archive -LiteralPath $exportZip -DestinationPath $stage
Write-WindowsText (Join-Path $templates 'HOW-TO-PLAYTEST.txt') (Join-Path $stage 'HOW-TO-PLAYTEST.txt') @{ '{{BUILD_ID}}' = $BuildId }
Write-WindowsText (Join-Path $templates 'Run with diagnostics.bat') (Join-Path $stage 'Run with diagnostics.bat')

Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)

# 3. Check the package before anyone receives it.
$archive = [IO.Compression.ZipFile]::OpenRead($zip)
try {
    $entries = @($archive.Entries | ForEach-Object { $_.FullName })
}
finally {
    $archive.Dispose()
}

foreach ($required in 'PrecisionArena.exe', 'PrecisionArena.pck', 'HOW-TO-PLAYTEST.txt', 'Run with diagnostics.bat') {
    if ($entries -notcontains $required) { Fail "$required is not at the root of the zip" }
}

$deepest = $entries | Sort-Object Length -Descending | Select-Object -First 1
$extracted = "C:\Users\$('x' * 20)\Downloads\$name\$deepest"
if ($extracted.Length -gt $maxExtractedPath) { Fail "after Extract All the deepest path is $($extracted.Length) characters (limit $maxExtractedPath): $deepest" }

$launchLog = Join-Path $logs 'playtest-launch.log'
if (Test-Path -LiteralPath $launchLog) { Remove-Item -LiteralPath $launchLog }
& (Join-Path $stage 'PrecisionArena.exe') --headless --quit-after 120 --log-file $launchLog | Out-Null
$launchExit = $LASTEXITCODE
$launchText = if (Test-Path -LiteralPath $launchLog) { Get-Content -LiteralPath $launchLog -Raw } else { '' }
if ($launchExit -ne 0 -or $launchText -notmatch 'M2 OK' -or $launchText -match 'SCRIPT ERROR|(?m)^ERROR:') {
    Fail "the packaged game didn't start cleanly (exit $launchExit); see $launchLog"
}

# 4. Report, and leave a checksum file testers can verify against.
$sha = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$zip.sha256", "$sha  $name.zip`n")
Write-Host "PLAYTEST PASS $BuildId"
Write-Host "  zip:      $zip"
Write-Host "  bytes:    $((Get-Item -LiteralPath $zip).Length)"
Write-Host "  sha256:   $sha"
Write-Host "  deepest path after Extract All: $($extracted.Length) characters"
Write-Host "  unzipped copy for a local try: $stage"
