function Get-ReleaseSource([string]$Root) {
    $commit = git -C $Root rev-parse --verify HEAD
    if ($LASTEXITCODE -ne 0 -or $commit -isnot [string] -or $commit -cnotmatch '\A[0-9a-f]{40}\z') {
        throw 'Could not identify the source commit.'
    }
    $changes = git -C $Root status --porcelain=v1 --untracked-files=normal
    if ($LASTEXITCODE -ne 0) { throw 'Could not check the source tree.' }
    return [pscustomobject]@{ Commit = $commit; Dirty = [bool]$changes }
}

function Get-RankedSteamLibrary {
    if (-not $env:PRECISION_ARENA_STEAMWORKS) { throw 'Set PRECISION_ARENA_STEAMWORKS to the SDK redistributable_bin folder.' }
    $native = Join-Path $env:PRECISION_ARENA_STEAMWORKS 'win64/steam_api64.dll'
    if (-not (Test-Path -LiteralPath $native -PathType Leaf)) { throw "Missing $native from PRECISION_ARENA_STEAMWORKS." }
    return $native
}
