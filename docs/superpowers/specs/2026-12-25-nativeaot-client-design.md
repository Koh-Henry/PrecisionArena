# NativeAOT client for Windows

**1A passed · Owner accepted 1B on 2026-12-26 · [Phase 3](2026-12-25-phase3-protection-design.md), step 1**

[Two live 1A runs passed](../../../research/nativeaot_steam_signin.md). Both exports signed in twice per run and passed the missing-DLL and wrong-pin controls. The [1B report](../../../research/nativeaot_client.md) records the owner's decision, two failed checks and the outstanding measurements. The ordinary release stays the default and NativeAOT remains opt-in. The estimate for step 1 remains 1–2 person-weeks.

## What we need to learn

Can the same Steam account reach the Ranked lobby in a NativeAOT Godot export and an ordinary export, with the server enforcing the same identity checks? A player should be able to return after signing out and use Local Practice with Steam closed.

[R1](../../../research/nativeaot_feasibility.md) marshalled a callback structure and exercised the missing-library path. Steamworks.NET's DLL lookup uses `Assembly.Location` (IL3000), and its callback registration raised IL2091. R1 never received a live ticket. The game also passed `--m0-smoke` and then failed before the menu when reading History. Testing sign-in in a small exported scene isolates the Steam question from those JSON changes while retaining Godot's actual library layout.

## Step 1A live sign-in experiment

### Setup

- Build **one disposable Godot scene** twice, ordinary and NativeAOT, using the [R1 project](../../../research/spikes/nativeaot/SpikeMain.cs) as precedent. Use stock Godot 4.7.2 .NET, the pinned .NET 10 toolchain and the existing Steam and channel adapters. Keep the probe in the research area, outside the solution, regular exports and package inputs. Scope AOT settings to the probe. Check the publish log, native output and runtime dynamic-code flag to distinguish the two artifacts.
- Use the [pinned Steamworks.NET package and SDK redistributable](../../toolchain-manifest.md#steamworks). Verify the SDK 1.65 `steam_api64.dll` digest, put it and `steam_appid.txt` (480) beside the executable and start in that directory. Confirm the loaded module is that copy. Keep each export and its user data separate. No SDK directory on the runtime search path.
- Use the existing OK-only server on loopback, its matching certificate pin and a **new disposable database**. Wait for Steam game-server logon. Pass a typed loopback endpoint and build ID to the probe. This intentionally avoids the game's config reader until 1B. Keep the owner's playtest board and real History untouched.
- Use an eligible account already signed in to Steam on the operator's PC. Run sequentially with no other Ranked connection for that account. Use a separate, explicit live run outside CI. The probe never asks for credentials, signs the user out of Steam or starts a round.

### One successful attempt

1. Call `SteamworksIdentity.StartRanked` on the sign-in worker. Let the identity own and run its callback pump. Keep the Godot main thread responsive and support cancellation.
2. Call `RankedConnection.SignInAsync` with `ChannelRankedTransport` and claim `none`. Let the identity wait for its own successful ticket callback before connecting. Keep the existing 10 s ticket deadline and 15 s connection/sign-in deadline.
3. Send the normal wire v3 `hello` over pinned WSS at `/ranked/v1`. The [server verifier](../../../server/PrecisionArena.Server/Identity/SteamIdentityVerifier.cs) must receive an explicit Steam `OK` for that pending identity. [Valve's session ticket lifecycle](https://partner.steamgames.com/doc/features/auth) separates starting validation from the callback that settles it.
4. Require a `welcome` for the **same Steam ID** and corroborate admission on the server. Locally compare IDs and report only whether they match. A loaded DLL, a ticket, or an accepted validation request alone earns no pass.
5. Close the connection, release the ticket through the existing owner, dispose the identity and wait for server cleanup. Repeat with a new identity and ticket in the same process, then exit cleanly. No stale callback may complete the second attempt. The database may contain a player and must contain zero rounds.

### How to judge the result

| Check | Required observation |
| --- | --- |
| Ordinary control, then AOT | Both attempts in each export meet all five steps. Repeat the ordinary control after an unexplained AOT failure. |
| Missing DLL in an isolated copy | Missing-runtime result before any ticket or connection. No crash or accidental load from another directory. |
| Steam closed, offered as a separate operator run | Clear failure before connection. Leave Steam under operator control. |
| Wrong WSS pin | No `hello` reaches the server, no welcome, ticket released, no fallback. A subsequent correct-pin attempt succeeds. |
| Cancel during ticket acquisition or sign-in | No stale welcome in the next attempt, no hanging pump, bounded shutdown. Use deterministic tests for races. |
| Server refusal, timeout, withdrawal | Existing identity and handshake tests cover non-OK including `NoLicenseOrExpired`, no callback, cancellation and loss after acceptance. Initial refusal creates no first-seen record. Withdrawal ends the accepted connection. A synthetic case cannot establish live account coverage. |

**Pass** requires the paired live successes, missing-DLL and wrong-pin controls, clean teardown and passing automated cases. Record unobserved manual cases separately. **Inconclusive** covers a failing control, unavailable Steam or account, missing prerequisites, or exhausted time without a diagnosis. **Fail** requires a reproducible AOT-specific failure with a working control. Keep the ordinary export on either non-pass outcome.

If AOT fails, separate library resolution, callback registration, ticket delivery and transport in the report. Try a narrowly scoped, package-relative resolution or metadata preservation fix only in the probe if the observation supports it. Re-run both exports and controls. Stop at the time box. Changing the binding, disabling trimming checks globally or relaxing authentication is outside 1A.

Record the revision, export IDs, toolchain, DLL digest, warnings, elapsed times by step, anonymized outcomes, cleanup and recommendation in a local research report with an [experiment log](../../../research/experiment_log.md) entry. Keep raw logs and generated files private and ignored. Never print or persist ticket bytes, account IDs, names, keys or authentication payloads in probe output. Avoid the older ticket-printing SteamCheck flow.

## Step 1B real game candidate

Proceed after the 1A review. Make NativeAOT an explicit **Windows x64 release export** choice. Keep the editor, debug export, ordinary release, tools and server on their existing paths. A failed AOT publish fails that candidate visibly. The ordinary package remains independently buildable.

### Data compatibility

Follow the ranked codec's [source generation](https://learn.microsoft.com/en-us/dotnet/standard/serialization/system-text-json/source-generation) pattern. Use generated type metadata and explicit typed enum converters. Preserve field names, nullability, required fields, depth, numeric rules, duplicate and unknown property rejection, encodings and size limits. Keep the same data contracts in both exports.

| Owner | Regression to demonstrate before accepting the change |
| --- | --- |
| `HistoryJson` | Reproduce the R1 menu failure with a known-good synthetic history file. Then load valid v1/v2 history, retain personal bests, handle invalid and newer files as today and reopen after saving a round. Keep the 2 MiB limit. |
| `ReplaySerializer` | Read all supported golden fixtures with zero mismatches, preserve decimal-string seeds, named enums and exact canonical output. Retain the 4 MiB limit and unsupported-schema refusal. Preserve `CreateOptions` for the server's `RankedRecordSerializer` and verify existing format 2 records. |
| `DiagnosticsSerializer` | Round-trip schema 2 with and without samples, reject invalid and oversized reports at the 8 MiB limit. Keep opt-in data local and readable by DevTools. |
| `RankedConfig` | Accept the packaged endpoint, reject files over 4,096 bytes, malformed JSON, duplicate fields and an invalid host, port, pin or build ID before starting Steam. |

Read each export's outputs with the other, including rollback to the ordinary game. Run the fixture checks against published AOT code as well as the ordinary test runner. Keep all schema versions, golden files, rules hashes and the ranked message codec stable.

### Export and acceptance

1. Use `TrimmerRootAssembly` for GodotSharp and the game assembly as in R1. Apply the AOT switch only to the export project. Check linker prerequisites, publish logs and actual outputs even when Godot exits zero. Review trimming warnings by call path. Keep project and dependency locks stable. No blanket warning suppression.
2. Give `check-export` an explicit AOT inventory tied to the build record. Keep the ordinary assembly checks intact. Verify the native game library, executable and PCK, preserve source and smoke-harness exclusions using release compile inputs and pack inspection, and reject PDBs, private maps, loose IL, test assets and unexpected files. Prove the checker rejects deliberately contaminated copies. Archive symbols privately.
3. Exercise the extracted offline and Ranked packages, including the exact Steam files and approved endpoint in `check-ranked-package`. Test a clean Windows machine and launch from a different working directory. Prove the packaged SDK copy and App ID still resolve correctly. Run the binding probe, visible menu, History, a complete offline practice round, replay self-check and clean exit with Steam closed.
4. Open Ranked in the real game. Require live OK, working social lookup, completed Chaos v1 over the Round channel and a separate WSS round with UDP unavailable before binding. Verify official results, refresh and reconnect, restart the server and verify the stored replays. Rehearse normal Steam exit during play with a `steamInvalid` abort and no award. A pin mismatch always stops play. Verify practice data stays separate.
5. Run the Windows and Linux regression suites, Godot smoke and package rehearsals. Use the [Phase 2 checklist](../../phase_2_test_checklist.md) for prior cases. Record AOT evidence separately, leaving unrelated hosted and unlicensed-account rows open. Repeat the [matched measurements](2026-12-25-phase3-protection-design.md#performance-and-compatibility) on the actual game.

**Exit** — Submit the checked package inventories, regression evidence, failed cases and cost comparison for review before adopting an AOT baseline. A broken export, login, replay or persistence contract keeps the ordinary release in place. Roll back by selecting the previous compatible package without migrating player data, resetting the Board or changing the host's authentication policy.
