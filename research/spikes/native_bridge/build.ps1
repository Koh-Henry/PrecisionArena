[CmdletBinding()]
param()
# Builds three x64 DLLs with MSVC into artifacts/spikes/native_bridge/: mt/ (static CRT), md/ (dynamic CRT) and
# v2/ (static CRT, ABI version 2 for the mismatch test), then records `dumpbin /dependents` for each.
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../../..')).Path
$out = Join-Path $root 'artifacts/spikes/native_bridge'
$source = Join-Path $PSScriptRoot 'native/pa_bridge.cpp'
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vs) { throw 'MSVC x64 tools not found (see research/spikes/check_prereqs.ps1)' }
$vcvars = Join-Path $vs 'VC\Auxiliary\Build\vcvars64.bat'

$variants = [ordered]@{ mt = '/MT'; md = '/MD'; v2 = '/MT /DPA_BRIDGE_ABI_VERSION=2' }
foreach ($name in $variants.Keys) {
    $dir = Join-Path $out $name
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    $cl = "cl /nologo /O2 /W4 /WX /LD /EHsc $($variants[$name]) `"$source`" /Fo`"$dir\\`" /Fe`"$dir\pa_bridge.dll`""
    cmd /c "call `"$vcvars`" >nul && $cl && dumpbin /nologo /dependents `"$dir\pa_bridge.dll`" > `"$dir\dependents.txt`""
    if ($LASTEXITCODE -ne 0) { throw "build $name failed ($LASTEXITCODE)" }
    Write-Output "$name -> $dir\pa_bridge.dll"
    Get-Content (Join-Path $dir 'dependents.txt') | Select-String '\.dll' | ForEach-Object { "  depends on $($_.Line.Trim())" }
}
