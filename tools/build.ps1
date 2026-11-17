$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$logs = Join-Path $root 'artifacts/logs'
New-Item -ItemType Directory -Force -Path $logs | Out-Null
$sln = Join-Path $root 'PrecisionArena.sln'

dotnet restore $sln --locked-mode 2>&1 | Tee-Object -FilePath (Join-Path $logs 'restore.log')
if ($LASTEXITCODE -ne 0) { [Console]::Error.WriteLine("restore failed ($LASTEXITCODE)"); exit $LASTEXITCODE }

dotnet build $sln --no-restore --configuration Debug 2>&1 | Tee-Object -FilePath (Join-Path $logs 'build.log')
if ($LASTEXITCODE -ne 0) { [Console]::Error.WriteLine("build failed ($LASTEXITCODE)"); exit $LASTEXITCODE }
