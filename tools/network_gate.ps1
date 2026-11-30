# Publishes the ranked network gate for linux-x64 and prints the WSL command that runs it. It never runs WSL, sudo or tc.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root 'artifacts/gate/linux-x64'

dotnet publish (Join-Path $root 'tests/Ranked.NetworkGate') -c Release -r linux-x64 --self-contained -o $out
if ($LASTEXITCODE -ne 0) { [Console]::Error.WriteLine("publish failed ($LASTEXITCODE)"); exit $LASTEXITCODE }

# C:\a\b becomes /mnt/c/a/b.
$full = (Resolve-Path $root).Path
$drive = $full.Substring(0, 1).ToLowerInvariant()
$repo = "/mnt/$drive" + $full.Substring(2).Replace('\', '/')

Write-Host ''
Write-Host 'Published. Run the gate yourself (it needs root and iproute2 (tc) in the distro; nothing here installs them):'
foreach ($mode in 'handshakes', 'rounds', 'wss') {
    Write-Host "wsl -d Ubuntu -u root -- bash `"$repo/tools/network_gate.sh`" all `"$repo/artifacts/gate/linux-x64`" `"$repo/artifacts/gate/reports`" $mode"
}
