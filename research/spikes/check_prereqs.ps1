[CmdletBinding()]
param()
# Reports which R1 spikes can run on this machine. Changes nothing; installs nothing.
$ErrorActionPreference = 'Continue'
. (Join-Path $PSScriptRoot 'find_scons.ps1')
function Has([string]$command) { [bool](Get-Command $command -ErrorAction SilentlyContinue) }

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs = $null
if (Test-Path -LiteralPath $vswhere) {
    $vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
}
$vcvars = if ($vs) { Join-Path $vs 'VC\Auxiliary\Build\vcvars64.bat' } else { $null }
$msvc = [bool]($vcvars -and (Test-Path -LiteralPath $vcvars))
$sdk = Test-Path -LiteralPath (Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\Include')
$python = Has 'python'
$sconsCommand = Get-SconsCommand
$scons = [bool]$sconsCommand
$cmake = Has 'cmake'
# Present only when the Windows Sandbox feature is enabled; checking the feature itself needs elevation.
$sandbox = Test-Path -LiteralPath (Join-Path $env:windir 'System32\WindowsSandbox.exe')

$found = [ordered]@{
    'MSVC C++ x64 tools (vcvars64.bat)' = $msvc
    'Windows SDK'                       = $sdk
    'Python'                            = $python
    'SCons'                             = $scons
    'CMake (optional)'                  = $cmake
    'Windows Sandbox'                   = $sandbox
}
$found.GetEnumerator() | ForEach-Object { '{0,-36} {1}' -f $_.Key, ($_.Value ? 'yes' : 'NO') }

''
"nativeaot:        $(if ($msvc -and $sdk) { 'can run' } else { 'blocked: NativeAOT links with the MSVC linker and the Windows SDK' })"
"native_bridge:    $(if ($msvc -and $sdk) { 'can run' } else { 'blocked: needs cl.exe and the Windows SDK' })$(if (-not $sandbox) { ' (the /MD clean-machine row also needs Windows Sandbox or a VM)' })"
"custom_templates: $(if ($msvc -and $sdk -and $python -and $scons) { 'can run' } else { 'blocked: needs MSVC, the Windows SDK, Python and SCons' })"
if ($vcvars) { "vcvars64: $vcvars" }
if ($scons) { "scons: $sconsCommand" }
