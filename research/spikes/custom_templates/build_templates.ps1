[CmdletBinding()]
param(
    # Skip the engine builds and reuse the templates from an earlier run of this script.
    [switch]$ExportOnly
)
# R1 custom .NET templates + PCK encryption coverage. Everything lands under artifacts/spikes/: the engine checkout in
# godot-src/, a throwaway key in keys/, and one folder per run. Nothing here is committed except this recipe.
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../../..')).Path
$spikes = Join-Path $root 'artifacts/spikes'
$src = Join-Path $spikes 'godot-src'
$runId = [DateTime]::UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", [Globalization.CultureInfo]::InvariantCulture)
$run = Join-Path $spikes "custom_templates/$runId"
New-Item -ItemType Directory -Force -Path $run, (Join-Path $spikes 'keys') | Out-Null
$godot = $env:PRECISION_ARENA_GODOT
if (-not $godot) { throw 'Set PRECISION_ARENA_GODOT to the pinned editor' }

. (Join-Path $PSScriptRoot '../find_scons.ps1')
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vs) { throw 'MSVC x64 tools not found (see research/spikes/check_prereqs.ps1)' }
$vcvars = Join-Path $vs 'VC\Auxiliary\Build\vcvars64.bat'
$scons = Get-SconsCommand
if (-not $scons) { throw 'SCons not found (see research/spikes/check_prereqs.ps1)' }
# The client renders with OpenGL (gl_compatibility), so the build leaves out D3D12 and AccessKit, whose SDKs are separate downloads.
$options = 'platform=windows module_mono_enabled=yes d3d12=no accesskit=no'

function New-Key([string]$name) {
    $bytes = [byte[]]::new(32)
    [Security.Cryptography.RandomNumberGenerator]::Fill($bytes)
    $hex = [Convert]::ToHexStringLower($bytes)
    Set-Content -LiteralPath (Join-Path $spikes "keys/$runId-$name.key") -Value $hex -NoNewline
    return Get-Key $hex
}

function Get-Key([string]$hex) {
    return [pscustomobject]@{ Hex = $hex; Fingerprint = [Convert]::ToHexStringLower([Security.Cryptography.SHA256]::HashData([Text.Encoding]::ASCII.GetBytes($hex))) }
}

function Invoke-Vc([string]$command, [string]$key) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    cmd /c "call `"$vcvars`" >nul && cd /d `"$src`" && set SCRIPT_AES256_ENCRYPTION_KEY=$key&& $command"
    if ($LASTEXITCODE -ne 0) { throw "failed ($LASTEXITCODE): $command" }
    Write-Output "took $([int]$timer.Elapsed.TotalMinutes) min: $command"
}

# Runs an export's smoke check and returns its exit code, first error line and whether it printed "M2 OK".
# A game that can't read its pack opens a message box and waits, even headless, so it is closed after 20 s.
function Invoke-Smoke([string]$exe, [string]$log, [string]$cache) {
    $psi = [Diagnostics.ProcessStartInfo]::new($exe)
    foreach ($a in '--headless', '--log-file', $log, '--', '--m0-smoke') { $psi.ArgumentList.Add($a) }
    $psi.UseShellExecute = $false
    $psi.RedirectStandardError = $true
    $psi.Environment['LOCALAPPDATA'] = $cache
    $p = [Diagnostics.Process]::Start($psi)
    $stderr = $p.StandardError.ReadToEndAsync()
    $hung = -not $p.WaitForExit(20000)
    if ($hung) { $p.Kill($true); $null = $p.WaitForExit(5000) }
    return [pscustomobject]@{
        Exit  = $hung ? 'closed after 20 s' : $p.ExitCode
        M2Ok  = (Test-Path $log) -and ((Get-Content $log -Raw) -match 'M2 OK')
        Error = $stderr.Result -split "`r?`n" | Where-Object { $_ -match '^(USER )?ERROR:' } | Select-Object -First 1
    }
}

# 1. Engine source at the pinned tag.
if (-not (Test-Path -LiteralPath $src)) { git clone --depth 1 --branch 4.7.2-stable https://github.com/godotengine/godot.git $src }
# E: records no file ownership, so git calls this checkout "dubious"; trust it for this one command only.
$tag = (git -c "safe.directory=$($src.Replace('\', '/'))" -C $src describe --tags --exact-match).Trim()
if ($tag -ne '4.7.2-stable') { throw "godot-src is at $tag, not 4.7.2-stable" }

# 2. Keys generated for this run; only their SHA-256 fingerprints leave artifacts/spikes/keys/.
$wrong = New-Key 'wrong'
$templates = Join-Path $spikes 'custom_templates/templates'
if (-not $ExportOnly) {
    # 3. .NET editor, glue, managed assemblies, then debug and release templates with the key compiled in.
    $key = New-Key 'template'
    Invoke-Vc "$scons $options target=editor" $key.Hex
    # The console build, because PowerShell does not wait for the windowed one.
    & (Join-Path $src 'bin/godot.windows.editor.x86_64.mono.console.exe') --headless --generate-mono-glue (Join-Path $src 'modules/mono/glue')
    if ($LASTEXITCODE -ne 0) { throw "glue generation failed ($LASTEXITCODE)" }
    python (Join-Path $src 'modules/mono/build_scripts/build_assemblies.py') "--godot-output-dir=$(Join-Path $src 'bin')" --godot-platform=windows
    if ($LASTEXITCODE -ne 0) { throw "managed assemblies failed ($LASTEXITCODE)" }
    Invoke-Vc "$scons $options target=template_debug" $key.Hex
    Invoke-Vc "$scons $options target=template_release" $key.Hex
    New-Item -ItemType Directory -Force -Path $templates | Out-Null
    Copy-Item (Join-Path $src 'bin/godot.windows.template_*.x86_64.mono.exe') -Destination $templates -Force
    Set-Content -LiteralPath (Join-Path $templates 'key.fingerprint') -Value $key.Fingerprint -NoNewline
}
else {
    # The key compiled into the saved templates, found by its fingerprint.
    $built = Get-Content -LiteralPath (Join-Path $templates 'key.fingerprint') -Raw
    $key = Get-ChildItem (Join-Path $spikes 'keys/*-template.key') | ForEach-Object { Get-Key (Get-Content -LiteralPath $_.FullName -Raw) } | Where-Object Fingerprint -eq $built | Select-Object -First 1
    if (-not $key) { throw "no key in $spikes/keys matches the saved templates" }
}

# 4. Export matrix on a copy of the client: encrypt_directory off/on, each exported with the template's key and with a wrong key,
# then the .NET files embedded in the encrypted pack. Godot unpacks those at launch, into a cache folder kept inside the run.
# The client references ../shared/*, so the copy mirrors client/, shared/ and the root build files side by side.
$mirror = Join-Path $run 'src'
New-Item -ItemType Directory -Force -Path $mirror | Out-Null
foreach ($item in 'client', 'shared') {
    robocopy (Join-Path $root $item) (Join-Path $mirror $item) /E /XD bin obj .godot /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "copying $item failed ($LASTEXITCODE)" }
}
foreach ($file in 'Directory.Build.props', 'global.json', '.editorconfig') { Copy-Item -LiteralPath (Join-Path $root $file) -Destination $mirror }
$client = Join-Path $mirror 'client'
$release = (Join-Path $templates 'godot.windows.template_release.x86_64.mono.exe').Replace('\', '/')
$debug = (Join-Path $templates 'godot.windows.template_debug.x86_64.mono.exe').Replace('\', '/')
$results = @()
foreach ($dir in 'false', 'true') {
    foreach ($case in @(@{ Name = 'right'; Key = $key }, @{ Name = 'wrong'; Key = $wrong }, @{ Name = 'right-embedded'; Key = $key; Embed = $true })) {
        if ($case.Embed -and $dir -eq 'false') { continue }
        $preset = (Get-Content (Join-Path $root 'client/export_presets.cfg') -Raw) `
            -replace 'encrypt_pck=false', 'encrypt_pck=true' `
            -replace 'encrypt_directory=false', "encrypt_directory=$dir" `
            -replace 'encryption_include_filters=""', 'encryption_include_filters="*"' `
            -replace 'dotnet/embed_build_outputs=false', "dotnet/embed_build_outputs=$($case.Embed ? 'true' : 'false')" `
            -replace 'custom_template/debug=""', "custom_template/debug=`"$debug`"" `
            -replace 'custom_template/release=""', "custom_template/release=`"$release`""
        Set-Content -LiteralPath (Join-Path $client 'export_presets.cfg') -Value $preset -NoNewline
        $out = Join-Path $run "dir-$dir-$($case.Name)"
        New-Item -ItemType Directory -Force -Path $out | Out-Null
        $env:GODOT_SCRIPT_ENCRYPTION_KEY = $case.Key.Hex
        & $godot --headless --path $client --import 2>&1 | Out-Null
        & $godot --headless --path $client --export-release 'Windows Desktop' (Join-Path $out 'PrecisionArena.exe') --log-file "$out.export.log" 2>&1 | Out-Null
        Remove-Item Env:GODOT_SCRIPT_ENCRYPTION_KEY
        # Godot exits 0 even when its dotnet publish fails, so the export log's ERROR lines are counted too.
        $exportErrors = @(Select-String -LiteralPath "$out.export.log" -Pattern '^ERROR:').Count
        # Logs and the unpacked files stay beside the export folder, so the inventory counts only what was exported.
        $cache = "$out-cache"
        New-Item -ItemType Directory -Force -Path $cache | Out-Null
        $exe = Join-Path $out 'PrecisionArena.exe'
        $smoke = Invoke-Smoke $exe "$out.smoke.log" $cache
        $unpacked = @(Get-ChildItem -LiteralPath $cache -Recurse -File -Filter 'PrecisionArena*.dll')
        $changedDllRan = $null
        if ($case.Embed) {
            # Add one byte to the end of an unpacked DLL: does the next launch notice, or replace the file?
            $dll = ($unpacked | Where-Object Name -eq 'PrecisionArena.Simulation.dll').FullName
            [IO.File]::AppendAllText($dll, 'x')
            $changed = (Get-FileHash -LiteralPath $dll).Hash
            $again = Invoke-Smoke $exe "$out.changed.smoke.log" $cache
            $changedDllRan = $again.M2Ok -and (Get-FileHash -LiteralPath $dll).Hash -eq $changed
        }
        dotnet run --project (Join-Path $root 'tools/DevTools') -c Release -- inventory $out --config release --build-id "templates-$runId" --out "$out.inventory.json" | Out-Null
        $inventory = Get-Content "$out.inventory.json" -Raw | ConvertFrom-Json
        $results += [pscustomobject]@{
            EncryptDirectory = $dir
            Key              = $case.Name
            ExportErrors     = $exportErrors
            SmokeExit        = $smoke.Exit
            M2Ok             = $smoke.M2Ok
            SmokeError       = $smoke.Error
            PckEntries       = $inventory.pck.entryCount
            EncryptedEntries = @($inventory.pck.entries | Where-Object encrypted).Count
            PckError         = $inventory.pckError
            OutsidePck       = $inventory.fileCount - 1
            UnpackedDlls     = $unpacked.Count
            ChangedDllRan    = $changedDllRan
        }
    }
}

# 5. Is the key in the exported game as 32 plain bytes?
$latin1 = [Text.Encoding]::Latin1
$plainKey = $latin1.GetString([IO.File]::ReadAllBytes((Join-Path $run 'dir-true-right/PrecisionArena.exe'))).Contains($latin1.GetString([Convert]::FromHexString($key.Hex)), [StringComparison]::Ordinal)

# 6. Summary: fingerprints only, never key material.
$summary = [ordered]@{ runId = $runId; tag = $tag; templateKeySha256 = $key.Fingerprint; wrongKeySha256 = $wrong.Fingerprint; keyIsPlainInExe = $plainKey; results = $results }
$summary | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $run 'summary.json')
$results | Select-Object * -ExcludeProperty SmokeError, PckError | Format-Table -AutoSize | Out-String -Width 220 | Write-Output
Write-Output "key present as plain bytes in the exported PrecisionArena.exe: $plainKey"
Write-Output "Files outside the PCK (the executable, and every data_* file unless embedded) are never encrypted; see each *.inventory.json."
