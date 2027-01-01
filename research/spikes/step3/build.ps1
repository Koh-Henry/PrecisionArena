# Make a matched set from one clean commit. Each export/startup probe is headless.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Review','Cost','Control')][string]$Set,
    [string]$CertificateDirectory,
    [string]$Output
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/../../..").Path
$artifacts = Join-Path $root 'artifacts'
$tools = Join-Path $root 'tools'
. (Join-Path $tools 'playtest/PackagePrerequisites.ps1')
$source = Get-ReleaseSource $root
if ($source.Dirty) { throw 'Use a clean checkout' }
$commit = $source.Commit
if (!$Output) { $Output = Join-Path $artifacts "spikes/step3/$Set-$($commit.Substring(0,7))" }
New-Item -ItemType Directory -Path $Output | Out-Null
$ranked = @{}
if ($Set -eq 'Cost') {
    $pin = (Get-Content -LiteralPath (Join-Path $CertificateDirectory 'pin.txt') -Raw).Trim()
    $ranked = @{ Ranked = $true; ServerHost = '127.0.0.1'; ServerPort = 7443; ServerPin = $pin }
}
$rounds = if ($Set -eq 'Review') { 'ReviewA','ReviewB' } else { $Set }
foreach ($round in $rounds) {
    $order = if ($round -eq 'ReviewB') { 'N','A','O' } else { 'O','A','N' }
    foreach ($variant in $order) {
        $label = "$round-$variant"
        $source = Get-ReleaseSource $root
        if ($source.Dirty -or $source.Commit -cne $commit) { throw 'Source changed' }
        $start = [Diagnostics.Stopwatch]::StartNew()
        $log = Join-Path $Output "$label.log"
        $study = @{}
        if ($Set -ne 'Control') { $study.Study = $round }
        $profileName = $variant -eq 'O' ? 'release' : 'nativeaot'
        $infoFile = Join-Path $artifacts "windows-x64-$profileName.build-info.json"
        if ($variant -eq 'N') {
            & (Join-Path $tools 'package_integrity.ps1') @study @ranked *> $log
        }
        else {
            & (Join-Path $tools 'export_windows.ps1') -Configuration Release -Preserve -NativeAot:($variant -eq 'A') @study *> $log
            if ($LASTEXITCODE) { throw "Export failed. See $log" }
            $id = (Get-Content $infoFile -Raw | ConvertFrom-Json).buildId
            & (Join-Path $tools 'package_playtest.ps1') -BuildId $id @ranked *>> $log
        }
        if ($LASTEXITCODE) { throw "Packaging failed. See $log" }
        $info = Get-Content $infoFile -Raw | ConvertFrom-Json
        if ($info.commit -cne $commit -or $info.dirty -or $info.profile -cne $profileName -or
            ([string]$info.study -cne [string]$study.Study) -or (($null -ne $info.integrity) -ne ($variant -eq 'N'))) {
            throw 'Unexpected build identity'
        }
        $folder = ($Set -eq 'Control' ? '' : 'internal-') + ($Set -eq 'Cost' ? 'ranked-playtest' : 'playtest')
        $zips = @(Get-ChildItem -LiteralPath "$artifacts/$folder/$($info.buildId)" -Filter '*.zip' -File)
        if ($zips.Count -ne 1) { throw 'Ambiguous package' }
        $zip = $zips[0]
        $hash = (Get-FileHash -LiteralPath $zip.FullName).Hash.ToLowerInvariant()
        if ([IO.File]::ReadAllText($zip.FullName + '.sha256').Trim() -cne "$hash  $($zip.Name)") { throw 'Wrong archive' }
        $symbols = Get-ChildItem "$artifacts/baselines/$($info.buildId)/symbols" -Recurse -File -Filter '*.pdb' | Measure-Object Length -Sum
        [ordered]@{
            id=$info.buildId; commit=$commit; variant=$variant; group=$round; archive=$zip.FullName
            sha256=$hash; bytes=$zip.Length; symbols=$symbols.Sum; setupMs=$start.ElapsedMilliseconds
        } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $Output "$label.json") -Encoding utf8NoBOM
        Write-Host "$label PASS $($info.buildId)"
    }
}
