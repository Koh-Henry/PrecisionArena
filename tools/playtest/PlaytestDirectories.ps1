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

# Rename on the same volume so a failed publication can restore the entire previous kit.
function Publish-PlaytestDirectory([string]$modeRoot, [string]$buildId, [string]$pending, [switch]$Force) {
    $destination = Get-PlaytestDirectory $modeRoot $buildId
    $previous = $null
    if ($Force -and (Test-Path -LiteralPath $destination)) {
        $previous = Get-PlaytestDirectory $modeRoot ([IO.Path]::GetRandomFileName())
        [IO.Directory]::Move($destination, $previous)
    }
    try { [IO.Directory]::Move($pending, $destination) }
    catch {
        if ($previous) {
            try { [IO.Directory]::Move($previous, $destination) }
            catch { throw "Publishing and rollback failed. Previous package retained at '$previous'. $($_.Exception.Message)" }
        }
        throw
    }
    if ($previous) {
        try { Remove-Item -LiteralPath $previous -Recurse -Force -ErrorAction Stop }
        catch { Write-Warning "Published '$destination' but could not finish removing the old copy at '$previous'. $($_.Exception.Message)" }
    }
    return $destination
}
