# NativeAOT-only preflight and evidence. Nothing in this directory belongs in a player zip.
function Get-NativeToolPath {
    if (!$IsWindows -or [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne 'X64') {
        throw 'NativeAOT requires Windows x64'
    }
    $vs = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer'
    $vswhere = Join-Path $vs 'vswhere.exe'
    if (!(Test-Path -LiteralPath $vswhere) -or !(& $vswhere -products '*' -latest -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath)) {
        throw 'NativeAOT requires vswhere and MSVC x64 build tools'
    }
    return $vs
}

function Confirm-NativePublish([string]$Client, [datetime]$Started, [string]$Log) {
    # Godot may exit successfully after a failed publish. Check only this game's fresh log.
    $publish = Get-ChildItem -Path "$env:APPDATA/Godot/mono/build_logs/*_ExportRelease/msbuild_log.txt" |
        Where-Object { $_.LastWriteTimeUtc -ge $Started.AddSeconds(-1) -and (Select-String -LiteralPath $_.FullName -SimpleMatch "$Client\PrecisionArena.Client.csproj" -Quiet) } |
        Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
    if (!$publish) { throw 'Missing fresh game publish log' }
    Copy-Item -LiteralPath $publish.FullName -Destination $Log
    if ((Select-String -LiteralPath $Log -Pattern ': error |-- FAILED' -Quiet) -or
        !(Select-String -LiteralPath $Log -SimpleMatch 'Generating native code' -Quiet)) {
        throw "Native publish failed or did not run, see $Log"
    }
    $reviewed = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'nativeaot_warnings.txt')
    foreach ($warning in Select-String -LiteralPath $Log -Pattern 'warning IL\d+:') {
        if ($warning.Line -notmatch 'warning (IL\d+: [^(]+)\(' -or $Matches[1] -cnotin $reviewed) {
            throw "Unreviewed linker warning at $Log line $($warning.LineNumber)"
        }
    }
}

function Save-NativeBuild([string]$Client, [string]$Export, [string]$BuildId, [string]$Destination) {
    New-Item -ItemType Directory -Path $Destination | Out-Null
    $obj = Join-Path $Client '.godot/mono/temp/obj/ExportRelease/win-x64'
    $response = @(Get-ChildItem -LiteralPath $obj -Recurse -Filter 'PrecisionArena.Client.ilc.rsp')
    if ($response.Count -ne 1) { throw 'Missing or ambiguous NativeAOT linker response file' }
    $record = [ordered]@{ buildId = $BuildId; inputs = @{}; outputs = @{} }
    foreach ($line in Get-Content -LiteralPath $response[0].FullName) {
        $path = ($line -replace '^-r:', '').Trim('"')
        if ($path -notmatch '[\\/]PrecisionArena\.[^\\/]+\.dll$') { continue }
        $name = [IO.Path]::GetFileName($path)
        if ($record.inputs.ContainsKey($name)) { throw "Duplicate linker input $name" }
        Copy-Item -LiteralPath $path -Destination $Destination
        $record.inputs[$name] = (Get-FileHash -LiteralPath $path).Hash.ToLowerInvariant()
    }
    foreach ($file in Get-ChildItem -LiteralPath $Export -Recurse -File) {
        $relative = [IO.Path]::GetRelativePath($Export, $file.FullName).Replace('\', '/')
        $record.outputs[$relative] = (Get-FileHash -LiteralPath $file.FullName).Hash.ToLowerInvariant()
    }
    $record | ConvertTo-Json | Set-Content -LiteralPath "$Destination/native-build.json" -Encoding utf8NoBOM
}
