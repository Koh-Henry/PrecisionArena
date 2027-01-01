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

function Publish-PlaytestDirectory([string]$ModeRoot, [string]$BuildId, [string]$Pending, [switch]$Force) {
    $outDir = Get-PlaytestDirectory $ModeRoot $BuildId
    $previous = $null
    if ($Force -and (Test-Path -LiteralPath $outDir)) {
        $previous = Get-PlaytestDirectory $ModeRoot ([IO.Path]::GetRandomFileName())
        [IO.Directory]::Move($outDir, $previous)
    }
    try { [IO.Directory]::Move($Pending, $outDir) }
    catch {
        if ($previous) {
            try { [IO.Directory]::Move($previous, $outDir) }
            catch { throw "Rollback failed. The previous package is at $previous. $($_.Exception.Message)" }
        }
        throw
    }
    if ($previous) {
        try { Remove-Item -LiteralPath $previous -Recurse -Force -ErrorAction Stop }
        catch { Write-Warning "Published '$outDir' but could not finish removing the old copy at '$previous'. $($_.Exception.Message)" }
    }
}
