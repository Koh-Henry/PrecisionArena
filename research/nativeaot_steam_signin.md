# NativeAOT and live Steam sign-in

**Step 1A passed on Windows x64 · 2026-12-25.** Both ordinary exports and both NativeAOT exports reached the Ranked lobby twice in one process. All eight welcomes matched the local Steam identity. No workaround was needed. Keep the ordinary release and review [step 1B](../docs/superpowers/specs/2026-12-25-nativeaot-client-design.md#step-1b-real-game-candidate) separately.

## What ran

[One headless Godot scene](spikes/nativeaot_steam/Probe.cs) used the game's `SteamworksIdentity.StartRanked`, `RankedConnection.SignInAsync`, monotonic clock and `ChannelRankedTransport`. A timing wrapper forwarded ticket requests and cancellations to the real identity. The probe used a typed loopback endpoint, the existing development certificate pin, wire v3 and claim `none`. This isolated Steam and WSS from the known [History startup failure](nativeaot_feasibility.md). The probe sent no round requests.

Each run used a separate temporary SQLite database and the unchanged Release server on `127.0.0.1:7443`. The runner waited for Steam game-server logon. The [verifier](../server/PrecisionArena.Server/Identity/SteamIdentityVerifier.cs) requires Steam OK before the [host](../server/PrecisionArena.Server/Connections/PlayerConnection.cs) admits a player. Each successful attempt required both that host admission and a matching welcome. The probe requested cancellation on close, disposed the connection and identity, and waited for the host's disconnect event before starting a fresh identity and ticket.

| Run | Export ID (UTC) | Live run (UTC) | Result on the disposable host |
| --- | --- | --- | --- |
| A | `20261225T213610Z` | `20261225T213834Z` | 4 admissions, 4 disconnects, no replacement, exit 0 |
| B · fresh exports | `20261225T214029Z` | `20261225T214148Z` | 4 admissions, 4 disconnects, no replacement, exit 0 |

Both hosts reported **one player, zero completed rounds, zero aborted rounds and zero replays** via `admin stats` after shutdown. The runner discarded the temporary databases. Each client ran in its own profile. The regular game, History and playtest database were outside the experiment.

## Timings

Milliseconds from a monotonic clock. Setup covers checking the loaded DLL and constructing the transport after Steam initialized. Ticket time ends at the client callback. The next interval includes WSS, server verification and the welcome. Total ends at the matching welcome and excludes disposal. Ordinary ran first both times. These samples establish functionality only.

| Run | Export | Attempt | Steam init | Setup | Ticket | WSS to welcome | Total | Disposal |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| A | Ordinary | 1 | 146 | 15 | 1173 | 1412 | 2746 | 31 |
| A | Ordinary | 2 | 59 | 8 | 558 | 1113 | 1738 | 25 |
| A | NativeAOT | 1 | 105 | 3 | 197 | 1186 | 1491 | 25 |
| A | NativeAOT | 2 | 73 | 4 | 511 | 1131 | 1719 | 26 |
| B | Ordinary | 1 | 149 | 11 | 1214 | 1443 | 2817 | 31 |
| B | Ordinary | 2 | 60 | 8 | 453 | 1140 | 1661 | 25 |
| B | NativeAOT | 1 | 110 | 2 | 218 | 1189 | 1519 | 24 |
| B | NativeAOT | 2 | 65 | 4 | 471 | 1139 | 1679 | 25 |

## Controls and limits

- **Missing DLL.** All four isolated copies reported `missingRuntime` before requesting a ticket. No admissions. With the file present, the probe checked the path of the loaded `steam_api64.dll` against the executable directory.
- **Wrong WSS pin.** Four refusals with `pinMismatch`, cancellation requested, no welcome, no server admission. The following correct-pin pairs all succeeded. The server log records connection outcomes, not Valve's internal ticket state.
- **Automation.** Locked restore and Release server build passed. **1,072 tests passed**, zero failed or skipped. ClientCore.Steam 58, ClientCore 526, Server 232 and Ranked.Integration 256. The suites cover pending-ticket cancellation, abandoned verification, retry ordering, timeout, initial non-OK including `NoLicenseOrExpired` and withdrawal after admission. These are deterministic cases.
- **Unobserved live.** Steam remained open. No unlicensed account, interrupted login or withdrawal was tried live. Full game startup, a visible menu, social lookup, UDP round play, persistence and performance remain for 1B. No hosted endpoint was used.

## Build evidence

Base `125bd950ffb4a2393bbdd4c31d1f68b4598e6a09` plus the uncommitted research probe. Godot 4.7.2 .NET `ed1daf0bf`, stock Windows templates, .NET SDK 10.0.403, ILCompiler 10.0.14, MSVC 14.44.35207, Steamworks.NET.AnyCPU 2026.165.3, App ID 480 and SDK 1.65. Both server and client used the [pinned native DLL](../docs/toolchain-manifest.md#steamworks), SHA-256 `e6d9bafb9a41e42fba7b21553db49f8719027af3f0deb23ff86cfc44d60e776d`.

| Export before Steam staging | Files | `SteamProbe.dll` bytes | Managed metadata | Runtime dynamic code | Distinct IL warnings |
| --- | ---: | ---: | --- | --- | ---: |
| Ordinary | 200 | 15,872 | Yes | Supported | 0 |
| NativeAOT | 3 | 25,747,456 | No | Unavailable | 28 |

Both AOT build logs show native compilation. Both reported the same 22 Godot warnings, four `RankedCodec` warnings (IL2026 and IL3050) and two Steamworks warnings (IL3000 for `Assembly.Location` and IL2091 for the marshaller). Keep these visible during 1B. The tested package layout worked with the executable directory as the working directory. Other launch directories remain unverified.

All ordinary files reproduced byte for byte. Only the AOT library differed between A and B. Its size and warning set matched. The reason for the byte difference was not investigated. Record each build separately for any future manifest.

| Library | SHA-256 |
| --- | --- |
| Ordinary A and B | `e9e1345f8f331480b582f589c169f3942c955e69c741257922626ad7d3cfa0be` |
| NativeAOT A | `baebb9606fbc1160ca49a19a2c4a7ed9ba7efa19c4c8c55a2ed4f377ab6ade1c` |
| NativeAOT B | `51511282818a348adb723ce145caf3bb281fecf6ae99676be0a7af525364c03a` |

## Reproduce locally

Run from the research worktree with the pinned Godot and Steamworks environment variables, Python 3 and PowerShell 7. Use an eligible signed-in Steam account with no other Ranked connection and free loopback port 7443 (TCP and UDP). Supply the existing dev certificate directory containing `ranked-dev.pfx` and `pin.txt`. Keep both outside Git.

~~~powershell
dotnet restore PrecisionArena.sln --locked-mode
dotnet build server/PrecisionArena.Server -c Release --no-restore
foreach ($suite in 'ClientCore.Steam.Tests','ClientCore.Tests','Server.Tests','Ranked.IntegrationTests') {
    dotnet test "tests/$suite" --no-restore -c Release
}
pwsh -NoProfile -File research/spikes/nativeaot_steam/export.ps1
# Use the export ID printed above. The last command contacts Steam.
$exportId = Read-Host 'Export ID'
python -B -u research/spikes/nativeaot_steam/run.py $exportId ../../artifacts/dev-certificate --live
~~~

[Export](spikes/nativeaot_steam/export.ps1) and [live checks](spikes/nativeaot_steam/run.py) are separate. Run A used the initial export commands. Run B exercised the saved export script. The runner stages the Steam files, runs both controls and the pair in order, and retains local evidence under `artifacts/spikes/aot-steam/<export-id>`. Automated check logs use `20261225T213354Z-checks`. Keep generated artifacts private.
