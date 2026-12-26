[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Path,
    [Parameter(Mandatory)][ValidateSet('Debug', 'Release', 'NativeAot')][string]$Configuration,
    [string]$NativeInputs,
    [string]$BuildId = 'unknown'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$cfg = $Configuration.ToLowerInvariant()
$folder = (Resolve-Path -LiteralPath $Path).Path.TrimEnd('\', '/')

dotnet build (Join-Path $root 'tools/DevTools/PrecisionArena.DevTools.csproj') --configuration Release --nologo -v q
if ($LASTEXITCODE -ne 0) { [Console]::Error.WriteLine("DevTools build failed ($LASTEXITCODE)"); exit 2 }
$devtools = Join-Path $root 'tools/DevTools/bin/Release/net10.0/PrecisionArena.DevTools.dll'

dotnet $devtools inventory $folder --config $cfg --build-id $BuildId --out "$folder.inventory.json"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$extra = @()
if ($cfg -eq 'nativeaot') { $extra = @('--native-inputs', $NativeInputs) }
dotnet $devtools check-export $folder --config $cfg --build-id $BuildId --allowlist (Join-Path $root 'tools/export_allowlist.json') --out "$folder.check.json" @extra
exit $LASTEXITCODE
