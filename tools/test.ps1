param([switch]$LinuxCI)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$logs = Join-Path $root 'artifacts/logs'
New-Item -ItemType Directory -Force -Path $logs | Out-Null

if (-not $LinuxCI) {
    dotnet restore (Join-Path $root 'PrecisionArena.sln') --locked-mode 2>&1 | Tee-Object -FilePath (Join-Path $logs 'restore.log')
    if ($LASTEXITCODE -ne 0) { [Console]::Error.WriteLine("restore failed ($LASTEXITCODE)"); exit $LASTEXITCODE }

    dotnet build (Join-Path $root 'tools/RankedDevClient/PrecisionArena.RankedDevClient.csproj') --no-restore `
        2>&1 | Tee-Object -FilePath (Join-Path $logs 'build-RankedDevClient.log')
    if ($LASTEXITCODE -ne 0) { [Console]::Error.WriteLine("RankedDevClient build failed ($LASTEXITCODE)"); exit $LASTEXITCODE }
}

$targets = @(
    @{ Name = 'Simulation';      Project = 'Simulation.Tests';       Assembly = 'PrecisionArena.Simulation' }
    @{ Name = 'Protocol';        Project = 'Protocol.Tests';         Assembly = 'PrecisionArena.Protocol' }
    @{ Name = 'ClientCore';      Project = 'ClientCore.Tests';       Assembly = 'PrecisionArena.ClientCore' }
    @{ Name = 'ClientCoreSteam'; Project = 'ClientCore.Steam.Tests'; Assembly = 'PrecisionArena.ClientCore.Steam' }
    if (-not $LinuxCI) {
        @{ Name = 'DevTools'; Project = 'DevTools.Tests'; Assembly = 'PrecisionArena.DevTools' }
    }
    @{ Name = 'Ranked'; Project = 'Ranked.Tests'; Assembly = 'PrecisionArena.Ranked' }
    # Run both full suites without instrumentation, including the loopback latency check.
    @{ Name = 'Server';            Project = 'Server.Tests' }
    @{ Name = 'RankedIntegration'; Project = 'Ranked.IntegrationTests' }
    if (-not $LinuxCI) {
        # Measure the client adapter separately through the game's transport against a loopback server.
        @{
            Name = 'ClientCoreChannel'
            Project = 'Ranked.IntegrationTests'
            Assembly = 'PrecisionArena.ClientCore.Channel'
            Filter = 'FullyQualifiedName~PrecisionArena.Ranked.IntegrationTests.ChannelTransportTests&FullyQualifiedName!~Loopback_rtt'
        }
    }
)

foreach ($t in $targets) {
    $project = Join-Path $root "tests/$($t.Project)/PrecisionArena.$($t.Project).csproj"
    if ($LinuxCI) {
        # The Linux job restores just the engine-free and server test projects.
        dotnet restore $project --locked-mode
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    }

    $trx = Join-Path $logs "$($t.Name).trx"
    $outputs = @($trx)
    $testArgs = @()
    if ($t.Filter) { $testArgs += @('--filter', $t.Filter) }
    $measure = $t.Assembly -and -not $LinuxCI
    if ($measure) {
        $coverageDir = Join-Path $logs "coverage-$($t.Name)/"
        $report = Join-Path $coverageDir 'coverage.cobertura.xml'
        $outputs += $report
        $testArgs += @(
            '/p:CollectCoverage=true', '/p:Threshold=80', '/p:ThresholdType=line',
            "/p:Include=[$($t.Assembly)]*", "/p:CoverletOutput=$coverageDir", '/p:CoverletOutputFormat=cobertura'
        )
    }
    foreach ($file in $outputs) {
        if (Test-Path -LiteralPath $file -PathType Leaf) { Remove-Item -LiteralPath $file }
    }

    dotnet test $project --no-restore --configuration Debug `
        --logger "trx;LogFileName=$($t.Name).trx" --results-directory $logs @testArgs `
        2>&1 | Tee-Object -FilePath (Join-Path $logs "test-$($t.Name).log")
    if ($LASTEXITCODE -ne 0) { [Console]::Error.WriteLine("$($t.Name) tests failed ($LASTEXITCODE)"); exit $LASTEXITCODE }

    $result = [xml](Get-Content -LiteralPath $trx -Raw)
    $summary = $result.TestRun.ResultSummary
    $counts = $summary.Counters
    $cases = @($result.TestRun.Results.UnitTestResult)
    $passed = @($cases | Where-Object outcome -eq 'Passed').Count
    if ($passed -eq 0) { throw "$($t.Name) ran no tests" }
    if ($summary.outcome -ne 'Completed' -or $counts.total -ne "$($cases.Count)" -or
        $counts.executed -ne "$passed" -or $counts.passed -ne "$passed" -or $counts.failed -ne '0') {
        throw "$($t.Name) has inconsistent test results in $trx"
    }
    if ($measure) {
        $coverage = [xml](Get-Content -LiteralPath $report -Raw)
        if ($coverage.coverage.'lines-valid' -notmatch '^[1-9][0-9]*$') { throw "$($t.Name) coverage measured zero lines" }
        if ($coverage.coverage.packages.package.name -cne $t.Assembly) { throw "Expected coverage of $($t.Assembly) in $report" }
    }
}

if (-not $LinuxCI) {
    # Compile only. Running the network gate needs Linux and netem.
    dotnet build (Join-Path $root 'tests/Ranked.NetworkGate/PrecisionArena.Ranked.NetworkGate.csproj') --no-restore `
        2>&1 | Tee-Object -FilePath (Join-Path $logs 'build-NetworkGate.log')
    if ($LASTEXITCODE -ne 0) { [Console]::Error.WriteLine("NetworkGate build failed ($LASTEXITCODE)"); exit $LASTEXITCODE }
}
