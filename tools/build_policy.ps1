[CmdletBinding()]
param([string]$OutputDirectory = (Join-Path $PSScriptRoot '../artifacts/spikes/step2/native'),
    [switch]$TestFixtures)
$ErrorActionPreference = 'Stop'
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$vs) { throw 'MSVC x64 tools not found' }
$vcvars = Join-Path $vs 'VC/Auxiliary/Build/vcvars64.bat'
$source = Join-Path $PSScriptRoot '../native/policy/pa_policy.cpp'
$test = Join-Path $PSScriptRoot '../tests/NativePolicy.Tests/policy_test.cpp'
New-Item -Path $OutputDirectory -ItemType Directory -Force | Out-Null
Push-Location -LiteralPath $OutputDirectory
try {
    $cl = 'cl /nologo /O2 /W4 /WX /MT /EHsc /guard:cf'
    $dll = "$cl /LD /DPA_BUILD /Z7 `"$source`" /link /DEBUG:FULL /PDBALTPATH:pa_policy.pdb /INCREMENTAL:NO /OPT:REF /OPT:ICF /Brepro"
    $probe = "$cl `"$test`" pa_policy.lib"
    & cmd.exe /d /c "call `"$vcvars`" >nul && $dll && $probe && dumpbin /nologo /dependents pa_policy.dll > dependents.txt"
    if ($LASTEXITCODE) { throw 'Native policy build failed' }
    & (Join-Path $OutputDirectory 'policy_test.exe')
    if ($LASTEXITCODE) { throw 'Native policy failed its reference comparison' }
    if ($TestFixtures) {
        $invalid = Join-Path $PSScriptRoot '../tests/NativePolicy.Tests/invalid_policy.cpp'
        $include = Join-Path $PSScriptRoot '../native/policy'
        $fixture = "$cl /LD /DPA_BUILD /I`"$include`" `"$invalid`""
        & cmd.exe /d /c "call `"$vcvars`" >nul && $fixture /DPA_VERSION=2 /Fe:wrong-version.dll && $fixture /DPA_VERSION=1 /Fe:error.dll"
        if ($LASTEXITCODE) { throw 'Native fixture build failed' }
    }
}
finally { Pop-Location }
