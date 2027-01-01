# Both release entry points must distinguish a clean tree from a Git command that produced no output.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$commit = git -C $root rev-parse --verify HEAD
if ($LASTEXITCODE -ne 0 -or $commit -isnot [string] -or $commit -cnotmatch '\A[0-9a-f]{40}\z') {
    throw 'Could not determine the Git commit for the release.'
}
$changes = git -C $root status --porcelain=v1 --untracked-files=all
if ($LASTEXITCODE -ne 0) { throw "Git status failed ($LASTEXITCODE). Cannot determine whether the release tree is clean." }
[pscustomobject]@{ Commit = $commit; Dirty = [bool]$changes }
