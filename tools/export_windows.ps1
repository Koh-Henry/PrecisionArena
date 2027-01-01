[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Debug', 'Release')][string]$Configuration,
    [switch]$NativeAot,
    [ValidateSet('ReviewA', 'ReviewB', 'Cost')][string]$Study,
    [ValidateSet('offline', 'loopback', 'hosted')][string]$IntegrityKind,
    [string]$PublicKey,
    [string]$EndpointDigest,
    [switch]$Zip,
    # Keeps the zip, inventory, check report, build info and symbols under artifacts/baselines/<buildId>/ (implies -Zip).
    [switch]$Preserve
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'
$logs = Join-Path $artifacts 'logs'
New-Item -ItemType Directory -Force -Path $logs | Out-Null
$client = Join-Path $root 'client'
$cfg = $Configuration.ToLowerInvariant()
$profileName = $NativeAot ? 'nativeaot' : $cfg

function Fail([string]$message, [int]$code = 1) {
    [Console]::Error.WriteLine("EXPORT FAIL ${cfg}: $message")
    exit $code
}

if ($NativeAot) {
    if ($cfg -ne 'release') { Fail '-NativeAot requires Release' 2 }
    . (Join-Path $PSScriptRoot 'nativeaot_export.ps1')
    $vs = Get-NativeToolPath
}
$godot = $env:PRECISION_ARENA_GODOT
if (-not $godot -or -not (Test-Path -LiteralPath $godot -PathType Leaf)) {
    [Console]::Error.WriteLine('Set PRECISION_ARENA_GODOT to the Godot 4.7.2 .NET console executable.')
    exit 2
}

# 1. Build ID: UTC time, short commit, and -dirty when the working tree has changes.
. (Join-Path $PSScriptRoot 'playtest/PackagePrerequisites.ps1')
try { $source = Get-ReleaseSource $root }
catch { Fail $_.Exception.Message }
$commit = $source.Commit
$dirty = $source.Dirty
if ($Study -and ($cfg -ne 'release' -or !$Preserve -or $dirty -or
        $Study -cnotin 'ReviewA','ReviewB','Cost' -or $IntegrityKind -eq 'hosted' -or
        ($Study -like 'Review*' -and $IntegrityKind -and $IntegrityKind -ne 'offline'))) {
    Fail 'study copies require a clean preserved release and offline review cases' 2
}
$buildId = [DateTime]::UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", [Globalization.CultureInfo]::InvariantCulture) + '-' + $commit.Substring(0, 7) + ($dirty ? '-dirty' : '')
$trustSource = $null
$integrity = $null
if ($IntegrityKind -or $PublicKey -or $EndpointDigest) {
    if (!$NativeAot -or !$Preserve -or $dirty -or $IntegrityKind -cnotin 'offline','loopback','hosted' -or
        $PublicKey -cnotmatch '\A[A-Za-z0-9+/]{122}==\z' -or
        ($IntegrityKind -eq 'offline' ? [bool]$EndpointDigest : $EndpointDigest -cnotmatch '\A[0-9a-f]{64}\z')) {
        Fail 'signed research requires a clean preserved AOT export, package kind, P-256 public key and matching endpoint selection' 2
    }
    $private = Join-Path $artifacts "symbols/$buildId"
    if (Test-Path -LiteralPath $private) { Fail 'build ID already exists' }
    $policy = Join-Path $private 'policy'
    & (Join-Path $PSScriptRoot 'build_policy.ps1') -OutputDirectory $policy
    $integrity = [ordered]@{
        kind = $IntegrityKind
        publicKey = $PublicKey
        endpointDigest = $EndpointDigest
        policySha256 = (Get-FileHash -LiteralPath (Join-Path $policy 'pa_policy.dll')).Hash.ToLowerInvariant()
    }
    $trustSource = Join-Path $private 'EmbeddedPackage.cs'
    @"
#nullable enable
using PrecisionArena.ClientCore;
namespace PrecisionArena.Client;
public partial class Main
{
    static partial void ConfigurePackage(ref PackageTrust? package) =>
        package = new("$buildId", "$IntegrityKind", "$PublicKey", "$EndpointDigest");
}
"@ | Set-Content -LiteralPath $trustSource -Encoding utf8NoBOM
}

# 2. A fresh output folder, deleted only after checking it is inside artifacts/.
$out = [IO.Path]::GetFullPath((Join-Path $artifacts "windows-x64-$profileName"))
if (-not $out.StartsWith([IO.Path]::GetFullPath($artifacts) + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    Fail "output folder $out is outside artifacts/" 2
}
if (Test-Path -LiteralPath $out) { Remove-Item -LiteralPath $out -Recurse -Force }
New-Item -ItemType Directory -Path $out | Out-Null

# Release builds the plain libraries from clean intermediates, so a stale (for example unoptimized) build cannot ship.
if ($cfg -eq 'release') {
    foreach ($stale in Get-ChildItem -Path (Join-Path $root 'shared/*/obj/ExportRelease'), (Join-Path $root 'shared/*/bin/ExportRelease') -Directory -ErrorAction SilentlyContinue) {
        Remove-Item -LiteralPath $stale.FullName -Recurse -Force
    }
}

# 3. Import, then export with the pinned preset.
& $godot --headless --path $client --import 2>&1 | Tee-Object -FilePath (Join-Path $logs "export-import-$profileName.log")
if ($LASTEXITCODE -ne 0) { Fail "import exited $LASTEXITCODE" }
$exportLog = Join-Path $logs "export-$profileName.log"
$started = [datetime]::UtcNow
$oldPath = $env:PATH
$previous = $env:PA_NATIVEAOT
$previousTrust = $env:PA_PACKAGE_TRUST
$previousStudy = $env:PA_STUDY
try {
    $env:PA_STUDY = $Study
    $env:PA_PACKAGE_TRUST = $trustSource
    $env:PA_NATIVEAOT = $NativeAot ? '1' : '0'
    if ($NativeAot) { $env:PATH = "$vs;$oldPath" }
    # Close stdin so the console wrapper cannot wait for a key on a failed publish.
    '' | & $godot --headless --path $client "--export-$cfg" 'Windows Desktop' (Join-Path $out 'PrecisionArena.exe') --log-file $exportLog 2>&1 | Out-Host
    $exportCode = $LASTEXITCODE
}
finally {
    $env:PATH = $oldPath
    $env:PA_NATIVEAOT = $previous
    $env:PA_PACKAGE_TRUST = $previousTrust
    $env:PA_STUDY = $previousStudy
}

# 4. The exporter can exit 0 without building (M0 saw it with no solution file), so check the log and the outputs too.
if ($NativeAot) {
    $publishLog = Join-Path $logs "$buildId-nativeaot-publish.log"
    Confirm-NativePublish $client $started $publishLog
}
if ($exportCode -ne 0) { Fail "export exited $exportCode" }
$bad = Select-String -LiteralPath $exportLog -Pattern 'ERROR:', 'Build failed' -SimpleMatch | Select-Object -First 1
if ($bad) { Fail "export log line $($bad.LineNumber): $($bad.Line)" }
foreach ($required in 'PrecisionArena.exe', 'PrecisionArena.pck', 'data_PrecisionArena.Client_windows_x86_64/PrecisionArena.Client.dll') {
    if (-not (Test-Path -LiteralPath (Join-Path $out $required) -PathType Leaf)) { Fail "missing $required" }
}

# 5. Release symbols leave the shipped folder for the private archive, keeping relative paths.
$symbols = $null
if ($cfg -eq 'release') {
    $symbols = Join-Path $artifacts "symbols/$buildId"
    foreach ($pdb in Get-ChildItem -LiteralPath $out -Recurse -File -Filter '*.pdb') {
        $target = Join-Path $symbols ([IO.Path]::GetRelativePath($out, $pdb.FullName))
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $target) | Out-Null
        Move-Item -LiteralPath $pdb.FullName -Destination $target
    }
}

$nativeInputs = $null
if ($NativeAot) {
    $nativeInputs = Join-Path $symbols 'native-inputs'
    Save-NativeBuild $client $out $buildId $nativeInputs
    Copy-Item -LiteralPath $publishLog -Destination $symbols
}

# 6. Build record, then inventory and checks; a violation fails the export.
$info = [ordered]@{
    buildId      = $buildId
    commit       = $commit
    dirty        = $dirty
    config       = $cfg
    profile      = $profileName
    study        = $Study
    integrity    = $integrity
    godotVersion = (& $godot --version | Select-Object -Last 1).Trim()
    dotnetSdk    = (dotnet --version).Trim()
    createdUtc   = [DateTime]::UtcNow.ToString('o', [Globalization.CultureInfo]::InvariantCulture)
    exportLog    = [IO.Path]::GetRelativePath($root, $exportLog).Replace('\', '/')
    zip          = $null
}
$infoPath = "$out.build-info.json"
$info | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $infoPath -Encoding utf8NoBOM
& (Join-Path $PSScriptRoot 'inventory_export.ps1') -Path $out -Configuration $profileName -BuildId $buildId -NativeInputs $nativeInputs
if ($LASTEXITCODE -ne 0) { Fail "export checks failed (see $out.check.json)" }

# 7. Exported smoke: the shipped executable, headless, honours the user arguments after --.
$exe = Join-Path $out ($cfg -eq 'debug' ? 'PrecisionArena.console.exe' : 'PrecisionArena.exe')
$smokeLog = Join-Path $logs "export-smoke-$profileName.log"
if (Test-Path -LiteralPath $smokeLog) { Remove-Item -LiteralPath $smokeLog }
$psi = [Diagnostics.ProcessStartInfo]::new($exe)
foreach ($a in '--headless', '--log-file', $smokeLog, '--', '--m0-smoke') { $psi.ArgumentList.Add($a) }
$psi.UseShellExecute = $false
$psi.WorkingDirectory = $out
$psi.Environment['APPDATA'] = Join-Path $artifacts "profiles/$buildId"
$psi.Environment['LOCALAPPDATA'] = $psi.Environment['APPDATA']
$process = [Diagnostics.Process]::Start($psi)
if (-not $process.WaitForExit(60000)) {
    $process.Kill($true)
    Fail 'exported smoke did not exit within 60 s'
}
if ($process.ExitCode -ne 0) { Fail "exported smoke exited $($process.ExitCode)" }
if (-not (Test-Path -LiteralPath $smokeLog -PathType Leaf)) { Fail "exported smoke wrote no log at $smokeLog" }
$smoke = Get-Content -LiteralPath $smokeLog -Raw
if ($smoke -notmatch 'M2 OK') { Fail 'exported smoke did not print M2 OK' }
if ($smoke -match 'SCRIPT ERROR|ERROR:') { Fail 'exported smoke logged an error' }

if ($cfg -eq 'release') {
    $expect = $integrity ? 'check_unavailable' : 'none'
    & (Join-Path $PSScriptRoot 'playtest/Test-GameStartup.ps1') -Game $exe -Log (Join-Path $logs "export-menu-$profileName.log") -ExpectedClaim $expect
}

# 8. Optional zip and preserved baseline.
if ($Zip -or $Preserve) {
    $zipPath = Join-Path $artifacts "PrecisionArena-$buildId-win-x64-$cfg.zip"
    if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($out, $zipPath, [IO.Compression.CompressionLevel]::Optimal, $false)
    $info.zip = [ordered]@{ file = (Split-Path -Leaf $zipPath); bytes = (Get-Item -LiteralPath $zipPath).Length; sha256 = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant() }
    $info | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $infoPath -Encoding utf8NoBOM
    if ($Preserve) {
        $keep = Join-Path $artifacts "baselines/$buildId"
        New-Item -ItemType Directory -Force -Path $keep | Out-Null
        Copy-Item -LiteralPath $zipPath -Destination $keep
        foreach ($suffix in 'build-info.json', 'inventory.json', 'check.json') {
            Copy-Item -LiteralPath "$out.$suffix" -Destination (Join-Path $keep "windows-x64-$cfg.$suffix")
        }
        if ($symbols -and (Test-Path -LiteralPath $symbols)) { Copy-Item -LiteralPath $symbols -Destination (Join-Path $keep 'symbols') -Recurse }
    }
}

Write-Output "EXPORT PASS $profileName $buildId"
