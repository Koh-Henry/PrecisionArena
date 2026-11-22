[CmdletBinding()]
param(
    # Folder the editor archive is extracted into.
    [Parameter(Mandatory)][string]$Destination,
    # Where downloaded archives are kept (git-ignored).
    [string]$Downloads = (Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts/downloads'),
    # Godot's per-user template root; the Windows template files go into <root>/<templatesFolder>/.
    [string]$TemplatesRoot = (Join-Path $env:APPDATA 'Godot/export_templates'),
    # Also compare each archive's SHA-512 with the publisher's checksum file.
    [switch]$CheckPublisherSums
)
# Installs the pinned Godot .NET editor and only the Windows x64 export templates. Writes the console
# executable's path as its only output. Never edits user environment variables.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$pins = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'godot-pins.json') -Raw | ConvertFrom-Json
$exe = Join-Path $Destination $pins.editor.executable
$templates = Join-Path $TemplatesRoot $pins.templatesFolder
$templateFiles = $pins.templates.include | ForEach-Object { Join-Path $templates ($_ -replace '^templates/', '') }

function Get-PinnedArchive($pin) {
    if ($pin.sha256 -notmatch '^[0-9a-f]{64}$') { throw "godot-pins.json has no SHA-256 for $($pin.file)" }
    New-Item -ItemType Directory -Force -Path $Downloads | Out-Null
    $path = Join-Path $Downloads $pin.file
    if (-not (Test-Path -LiteralPath $path)) {
        Write-Host "Downloading $($pin.url)"
        Invoke-WebRequest -Uri $pin.url -OutFile "$path.part"
        Move-Item -LiteralPath "$path.part" -Destination $path -Force
    }
    $actual = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actual -ne $pin.sha256) {
        Remove-Item -LiteralPath $path
        throw "SHA-256 mismatch for $($pin.file): expected $($pin.sha256), got $actual"
    }
    Write-Host "Verified $($pin.file) $actual"
    return $path
}

$cached = (Test-Path -LiteralPath $exe) -and -not ($templateFiles | Where-Object { -not (Test-Path -LiteralPath $_) })
if ($cached -and -not $CheckPublisherSums) {
    Write-Host "Using the installed editor and templates (cache keyed on godot-pins.json)"
}
else {
    $editorZip = Get-PinnedArchive $pins.editor
    $templateZip = Get-PinnedArchive $pins.templates
    if ($CheckPublisherSums) {
        $sumsPath = Join-Path $Downloads 'SHA512-SUMS.txt'
        Invoke-WebRequest -Uri $pins.publisherSums -OutFile $sumsPath
        $sums = Get-Content -LiteralPath $sumsPath
        foreach ($archive in $editorZip, $templateZip) {
            $name = Split-Path -Leaf $archive
            $sha512 = (Get-FileHash -LiteralPath $archive -Algorithm SHA512).Hash.ToLowerInvariant()
            $listed = foreach ($line in $sums) { if ($line -match "^([0-9a-f]{128})\s+$([regex]::Escape($name))\s*$") { $Matches[1] } }
            if ($listed -ne $sha512) { throw "publisher SHA-512 mismatch for ${name}: listed '$listed', got $sha512" }
            Write-Host "Publisher SHA-512 matches for $name"
        }
    }

    [IO.Compression.ZipFile]::ExtractToDirectory($editorZip, $Destination, $true)
    New-Item -ItemType Directory -Force -Path $templates | Out-Null
    $zip = [IO.Compression.ZipFile]::OpenRead($templateZip)
    try {
        foreach ($name in $pins.templates.include) {
            $entry = $zip.GetEntry($name)
            if (-not $entry) { throw "$name is not in $($pins.templates.file)" }
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $templates ($name -replace '^templates/', '')), $true)
        }
    }
    finally {
        $zip.Dispose()
    }
}

if (-not (Test-Path -LiteralPath $exe)) { throw "the editor archive did not contain $($pins.editor.executable)" }
Write-Output $exe
