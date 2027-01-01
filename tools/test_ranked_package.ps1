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
    # Some cases expect a nonzero exit. Check both the status and the reason here.
    $PSNativeCommandUseErrorActionPreference = $false
    $text = & pwsh -NoProfile -File $scriptPath -BuildId $BuildId @Options 2>&1 | Out-String
    $code = $LASTEXITCODE
    if ($ExpectFailure) {
        if ($code -eq 0 -or $text -notmatch $ExpectFailure) { throw "Expected '$ExpectFailure', got $text" }
    }
    elseif ($code -ne 0 -or $text -notmatch "PLAYTEST PASS $BuildId") { throw "Package failed: $text" }
}

function Get-RehearsalArchive([string]$Mode, [int]$Port, [string]$ExpectedHost = '127.0.0.1') {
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
        if (-not $archive.GetEntry('THIRD-PARTY-NOTICES.txt')) { throw "No third-party notices in the $Mode archive." }
        if ($Port) {
            $reader = [IO.StreamReader]::new($config.Open())
            try { $endpoint = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
            if ($endpoint.host -cne $ExpectedHost -or $endpoint.port -ne $Port -or $endpoint.pin -cne $ServerPin -or $endpoint.buildId -cne $BuildId) {
                throw 'The packaged endpoint differs from the request.'
            }
            if ($Mode -eq 'hosted-playtest') {
                if ($files[0].Name -cne "PrecisionArena-Hosted-$($BuildId.Split('-')[-1]).zip") { throw 'Wrong hosted zip name.' }
                $reader = [IO.StreamReader]::new($archive.GetEntry('HOW-TO-PLAYTEST.txt').Open())
                try { $guide = $reader.ReadToEnd() } finally { $reader.Dispose() }
                if ($guide -match 'start the matching server' -or $guide -notmatch 'Friends' -or $guide -notmatch 'Refresh') {
                    throw 'Wrong hosted guide.'
                }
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

    $localHash = (Get-FileHash -LiteralPath $rankedPath).Hash
    $localChecksum = (Get-FileHash -LiteralPath "$rankedPath.sha256").Hash
    $hosted = @('-Ranked', '-Hosted', '-ServerHost', 'arena.example.test', '-ServerPin', $ServerPin)
    Invoke-Package ($hosted + @('-ServerPort', '7444'))
    $hostedPath = Get-RehearsalArchive 'hosted-playtest' 7444 'arena.example.test'
    Invoke-Package ($hosted + @('-ServerPort', '7443', '-Force'))
    if ((Get-RehearsalArchive 'hosted-playtest' 7443 'arena.example.test') -ne $hostedPath) { throw 'Hosted path changed.' }
    if ($localHash -ne (Get-FileHash -LiteralPath $rankedPath).Hash) { throw 'Local Ranked zip changed.' }
    if ($before -ne (Get-FileHash -LiteralPath $practicePath).Hash) { throw 'Practice zip changed.' }

    Invoke-Package @('-Hosted') 'Hosted requires.*Ranked'
    Invoke-Package ($replace + '-Hosted') 'hosted.*loopback'

    . (Join-Path $PSScriptRoot 'playtest/RankedEndpoint.ps1')
    $expected = @{ ServerHost = 'arena.example.test'; ServerPort = 7443; ServerPin = $ServerPin; BuildId = $BuildId; Hosted = $true }
    $endpoint = @{ host = 'arena.example.test'; port = 7443; pin = $ServerPin; buildId = $BuildId }
    Assert-RankedEndpoint $endpoint @expected
    $otherPin = ($ServerPin[0] -ceq 'a' ? 'b' : 'a') + $ServerPin.Substring(1)
    $changes = @{ host = 'other.example.test'; port = 7444; pin = $otherPin; buildId = 'another-build' }
    foreach ($field in $changes.Keys) {
        $altered = $endpoint.Clone()
        $altered[$field] = $changes[$field]
        try { Assert-RankedEndpoint $altered @expected } catch { continue }
        throw "Accepted an altered $field in the hosted endpoint."
    }
    foreach ($invalid in 'LOCALHOST', '127.1.2.3', '0.0.0.0', '::1', '::') {
        $endpoint.host = $expected.ServerHost = $invalid
        try { Assert-RankedEndpoint $endpoint @expected } catch { continue }
        throw "Accepted $invalid as a hosted address."
    }

    Invoke-Package $ranked 'requires.*ServerPort'
    Invoke-Package @('-ServerPort', '7443') 'requires.*Ranked'
    $sdk = $env:PRECISION_ARENA_STEAMWORKS
    try {
        $env:PRECISION_ARENA_STEAMWORKS = $null
        Invoke-Package $replace 'PRECISION_ARENA_STEAMWORKS'
    }
    finally { $env:PRECISION_ARENA_STEAMWORKS = $sdk }

    $notices = Join-Path $fixture 'tools/playtest/THIRD-PARTY-NOTICES.txt'
    Move-Item -LiteralPath $notices -Destination "$notices.aside"
    try {
        Invoke-Package @('-Force') 'missing.*THIRD-PARTY-NOTICES'
        Invoke-Package $replace 'missing.*THIRD-PARTY-NOTICES'
    }
    finally { Move-Item -LiteralPath "$notices.aside" -Destination $notices }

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
    if ((Get-FileHash -LiteralPath (Get-RehearsalArchive 'ranked-playtest' 7444)).Hash -ne $localHash -or
        (Get-FileHash -LiteralPath "$rankedPath.sha256").Hash -ne $localChecksum) {
        throw 'Rejected replacement changed the Ranked archive or checksum.'
    }
    Write-Host "RANKED REHEARSAL PASS $BuildId (disposable copies only, no local kits published)"
}
finally {
    Pop-Location
    if ((Split-Path -Parent $temp) -ne [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath())) {
        throw 'Refusing to remove a fixture outside the temporary directory.'
    }
    Remove-Item -LiteralPath $temp -Recurse -Force
}
