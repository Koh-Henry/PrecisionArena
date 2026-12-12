$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$logs = Join-Path $root 'artifacts/logs'
New-Item -ItemType Directory -Force -Path $logs | Out-Null
$sln = Join-Path $root 'PrecisionArena.sln'

dotnet restore $sln --locked-mode 2>&1 | Tee-Object -FilePath (Join-Path $logs 'restore.log')
if ($LASTEXITCODE -ne 0) { [Console]::Error.WriteLine("restore failed ($LASTEXITCODE)"); exit $LASTEXITCODE }

$targets = @(
    @{ Name = 'Simulation'; Project = 'tests/Simulation.Tests/PrecisionArena.Simulation.Tests.csproj'; Include = '[PrecisionArena.Simulation]*' },
    @{ Name = 'Protocol';   Project = 'tests/Protocol.Tests/PrecisionArena.Protocol.Tests.csproj';     Include = '[PrecisionArena.Protocol]*' },
    @{ Name = 'ClientCore'; Project = 'tests/ClientCore.Tests/PrecisionArena.ClientCore.Tests.csproj'; Include = '[PrecisionArena.ClientCore]*' },
    @{ Name = 'ClientCoreSteam'; Project = 'tests/ClientCore.Steam.Tests/PrecisionArena.ClientCore.Steam.Tests.csproj'; Include = '[PrecisionArena.ClientCore.Steam]*' },
    @{ Name = 'DevTools';   Project = 'tests/DevTools.Tests/PrecisionArena.DevTools.Tests.csproj';     Include = '[PrecisionArena.DevTools]*' },
    @{ Name = 'Ranked';     Project = 'tests/Ranked.Tests/PrecisionArena.Ranked.Tests.csproj';     Include = '[PrecisionArena.Ranked]*' }
)

foreach ($t in $targets) {
    $project = Join-Path $root $t.Project
    $coverageDir = Join-Path $logs "coverage-$($t.Name)/"
    dotnet test $project --no-restore --configuration Debug `
        --logger "trx;LogFileName=$($t.Name).trx" --results-directory $logs `
        /p:CollectCoverage=true /p:Threshold=80 /p:ThresholdType=line `
        "/p:Include=$($t.Include)" "/p:CoverletOutput=$coverageDir" /p:CoverletOutputFormat=cobertura `
        2>&1 | Tee-Object -FilePath (Join-Path $logs "test-$($t.Name).log")
    if ($LASTEXITCODE -ne 0) { [Console]::Error.WriteLine("$($t.Name) tests failed ($LASTEXITCODE)"); exit $LASTEXITCODE }
    $coverage = [xml](Get-Content (Join-Path $coverageDir 'coverage.cobertura.xml'))
    if ([int]$coverage.coverage.'lines-valid' -eq 0) { [Console]::Error.WriteLine("$($t.Name): coverage measured zero lines"); exit 1 }
}

# The ranked host and its end-to-end tests run without coverage.
$plain = @(
    @{ Name = 'Server';            Project = 'tests/Server.Tests/PrecisionArena.Server.Tests.csproj' },
    @{ Name = 'RankedIntegration'; Project = 'tests/Ranked.IntegrationTests/PrecisionArena.Ranked.IntegrationTests.csproj' }
)

foreach ($t in $plain) {
    $project = Join-Path $root $t.Project
    dotnet test $project --no-restore --configuration Debug `
        --logger "trx;LogFileName=$($t.Name).trx" --results-directory $logs `
        2>&1 | Tee-Object -FilePath (Join-Path $logs "test-$($t.Name).log")
    if ($LASTEXITCODE -ne 0) { [Console]::Error.WriteLine("$($t.Name) tests failed ($LASTEXITCODE)"); exit $LASTEXITCODE }
}

# The network gate runner is not run here (it needs WSL and netem), but it must keep compiling.
dotnet build (Join-Path $root 'tests/Ranked.NetworkGate/PrecisionArena.Ranked.NetworkGate.csproj') --no-restore `
    2>&1 | Tee-Object -FilePath (Join-Path $logs 'build-NetworkGate.log')
if ($LASTEXITCODE -ne 0) { [Console]::Error.WriteLine("NetworkGate build failed ($LASTEXITCODE)"); exit $LASTEXITCODE }
