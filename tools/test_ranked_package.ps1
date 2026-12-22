[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$BuildId,
    [Parameter(Mandatory)][string]$ServerPin
)
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'The playtest rehearsal launches a Windows export and requires Windows.' }
if ($BuildId -cnotmatch '\A[0-9]{8}T[0-9]{6}Z-[0-9a-f]{7}\z') { throw 'Expected a clean preserved BuildId.' }

$root = Split-Path -Parent $PSScriptRoot
$source = Join-Path $root "artifacts/baselines/$BuildId"
$temp = [IO.Directory]::CreateTempSubdirectory('pa-ranked-').FullName
$fixture = Join-Path $temp 'repo'
$scriptPath = Join-Path $fixture 'tools/package_playtest.ps1'
$baseline = Join-Path $fixture "artifacts/baselines/$BuildId"

function Invoke-Package([string[]]$Options, [string]$ExpectFailure) {
    $text = & pwsh -NoProfile -File $scriptPath -BuildId $BuildId @Options 2>&1 | Out-String
    if ($ExpectFailure) {
        if ($LASTEXITCODE -eq 0 -or $text -notmatch $ExpectFailure) { throw "Expected '$ExpectFailure', got $text" }
    }
    elseif ($LASTEXITCODE -ne 0 -or $text -notmatch "PLAYTEST PASS $BuildId") { throw "Package failed: $text" }
}

function Get-RehearsalArchive([string]$Mode, [int]$Port) {
    $files = @(Get-ChildItem -LiteralPath (Join-Path $fixture "artifacts/$Mode/$BuildId") -Filter '*.zip' -File)
    if ($files.Count -ne 1) { throw "Expected one $Mode archive." }
    $path = $files[0].FullName
    $hash = (Get-FileHash -LiteralPath $path).Hash.ToLowerInvariant()
    if ((Get-Content -Raw -LiteralPath "$path.sha256").TrimEnd() -cne "$hash  $($files[0].Name)") {
        throw "Incorrect $Mode checksum."
    }

    $archive = [IO.Compression.ZipFile]::OpenRead($path)
    try {
        $config = $archive.GetEntry('ranked_server.json')
        if ($Port) {
            $reader = [IO.StreamReader]::new($config.Open())
            try { $endpoint = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
            if ($endpoint.host -cne '127.0.0.1' -or $endpoint.port -ne $Port -or $endpoint.pin -cne $ServerPin -or $endpoint.buildId -cne $BuildId) {
                throw 'The packaged endpoint differs from the request.'
            }
        }
        elseif ($config -or $archive.GetEntry('steam_appid.txt') -or $archive.GetEntry('steam_api64.dll')) {
            throw 'Ranked files in practice archive.'
        }
    }
    finally { $archive.Dispose() }
    return $path
}

Push-Location -LiteralPath $temp
try {
    # Copy the packaging inputs only. Leave real packages, certificates and the preserved build untouched.
    New-Item -ItemType Directory -Path $baseline, (Join-Path $fixture 'tools') | Out-Null
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'package_playtest.ps1') -Destination $scriptPath
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'playtest') -Destination (Join-Path $fixture 'tools') -Recurse
    Copy-Item -LiteralPath (Join-Path $root 'global.json'), (Join-Path $root 'Directory.Build.props') -Destination $fixture
    foreach ($project in 'tools/DevTools', 'shared/ClientCore', 'shared/Simulation', 'shared/Protocol') {
        foreach ($file in Get-ChildItem -LiteralPath (Join-Path $root $project) -File -Recurse) {
            $relative = [IO.Path]::GetRelativePath($root, $file.FullName)
            if ($relative -match '\\(obj|bin)\\' -or $file.Extension -notin '.cs', '.csproj') { continue }
            $destination = Join-Path $fixture $relative
            [IO.Directory]::CreateDirectory((Split-Path -Parent $destination)) | Out-Null
            Copy-Item -LiteralPath $file.FullName -Destination $destination
        }
    }
    $zipName = "PrecisionArena-$BuildId-win-x64-release.zip"
    foreach ($file in $zipName, 'windows-x64-release.build-info.json', 'windows-x64-release.check.json') {
        Copy-Item -LiteralPath (Join-Path $source $file) -Destination $baseline
    }

    # Launch from outside the fixture. Change the port to prove that Force replaced the Ranked package.
    $ranked = @('-Ranked', '-ServerHost', '127.0.0.1', '-ServerPin', $ServerPin)
    Invoke-Package ($ranked + @('-ServerPort', '7443'))
    $rankedPath = Get-RehearsalArchive 'ranked-playtest' 7443
    Invoke-Package
    $practicePath = Get-RehearsalArchive 'playtest'
    $before = (Get-FileHash -LiteralPath $practicePath).Hash
    $replace = $ranked + @('-ServerPort', '7444', '-Force')
    Invoke-Package $replace
    if ((Get-RehearsalArchive 'ranked-playtest' 7444) -ne $rankedPath) { throw 'Ranked path changed.' }
    $after = (Get-FileHash -LiteralPath (Get-RehearsalArchive 'playtest')).Hash
    if ($practicePath -eq $rankedPath -or $before -ne $after) { throw 'Practice archive changed' }

    Invoke-Package $ranked 'requires.*ServerPort'
    Invoke-Package @('-ServerPort', '7443') 'requires.*Ranked'
    $sdk = $env:PRECISION_ARENA_STEAMWORKS
    try {
        $env:PRECISION_ARENA_STEAMWORKS = $null
        Invoke-Package $replace 'PRECISION_ARENA_STEAMWORKS'
    }
    finally { $env:PRECISION_ARENA_STEAMWORKS = $sdk }

    $infoPath = Join-Path $baseline 'windows-x64-release.build-info.json'
    $info = Get-Content -LiteralPath $infoPath -Raw | ConvertFrom-Json
    $info.dirty = $true
    $info | ConvertTo-Json | Set-Content -LiteralPath $infoPath
    Invoke-Package $replace 'uncommitted changes'
    $info.dirty = $false
    $info | ConvertTo-Json | Set-Content -LiteralPath $infoPath

    $zip = Join-Path $baseline $zipName
    $archive = [IO.Compression.ZipFile]::Open($zip, [IO.Compression.ZipArchiveMode]::Update)
    try { $archive.CreateEntry(('long/' * 30) + 'file.txt') | Out-Null } finally { $archive.Dispose() }
    Invoke-Package $replace 'SHA-256'
    $info.zip.sha256 = (Get-FileHash -LiteralPath $zip).Hash.ToLowerInvariant()
    $info | ConvertTo-Json | Set-Content -LiteralPath $infoPath
    Invoke-Package $replace 'deepest path.*limit 220'
    Write-Host "RANKED REHEARSAL PASS $BuildId (practice SHA-256 unchanged: $after)"
}
finally {
    Pop-Location
    if ((Split-Path -Parent $temp) -ne [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath())) {
        throw 'Refusing to remove a fixture outside the temporary directory.'
    }
    Remove-Item -LiteralPath $temp -Recurse -Force
}
