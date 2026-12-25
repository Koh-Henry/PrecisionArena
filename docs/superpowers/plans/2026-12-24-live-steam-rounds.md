# Live Steam Rounds Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Two Steam friends on separate networks can finish independent Ranked Chaos rounds and compare durable global standings.

**Architecture:** Keep the Godot game, authoritative round, pinned WSS lobby, DTLS channel and SQLite writer from [PR #23](https://github.com/Koh-Henry/PrecisionArena/pull/23). Tighten admission in the existing .NET host. Pair a checked Windows zip with one versioned Ubuntu service release, keeping its key and board outside the release tree.

**Tech Stack:** .NET SDK 10.0.403, net10.0, Godot 4.7.2 .NET, Steamworks.NET.AnyCPU 2026.165.3, xUnit, PowerShell 7, Bash and systemd.

**Spec:** [Approved Phase 2, Plan 4B design](../specs/2026-12-24-live-steam-rounds-design.md). Read with [ADR-0003](../../decisions/0003-ranked-server-dotnet-round-channel.md) and [ADR-0004](../../decisions/0004-ranked-durable-results.md). Base commit `e62f70e`.

## Global Constraints

- Any unblocked, eligible account can play. Require Steam `OK` everywhere on App ID 480. Friends filters scores only.
- Preserve wire v3 on `/ranked/v1`, `chaos_click_v1`, radius 32, 7,200 ticks at 120 Hz, individual three-second countdowns, scoring, board ID and storage schema.
- A pinned key mismatch ends the connection. WSS fallback counts only when chosen before binding. Once bound, no downgrade. Only confirmed saves earn official results. Never resubmit on uncertainty.
- Use the same clean commit for both builds. Keep private keys, identities, databases, logs, replays, SDK files and binaries out of Git. Preserve the owner's local data and offline practice.
- Use disposable data and fake identities in automation. Keep the internet checks unchecked until observed. Rental, installation, deployment and distribution each require separate authorization. No home ingress.

## Review Focus

1. A ticket changes to `NoLicenseOrExpired` after acceptance. Withdraw exactly once, without affecting the other player (Tasks 1 and 3).
2. A dropped handshake or an upgraded socket behind a shared IP must release its place exactly once (Task 2).
3. A hosted rebuild for the same build ID must leave both existing local zips intact (Task 4).
4. A reboot with a missing or zero-byte database must stop without creating an empty board (Tasks 5 and 6).
5. A failed backup during erasure must never make an old snapshot eligible again (Task 7).

---

## File map and checks

| Path abbreviation | Ownership |
| --- | --- |
| `S` = `server/PrecisionArena.Server` | Steam verification, Kestrel and database startup |
| `U` = `tests/Server.Tests`, `I` = `tests/Ranked.IntegrationTests` | Focused xUnit checks and real loopback connections |
| `tools/playtest` and `tools/*.ps1` | Zip, rehearsal and Windows release commands |
| `H` = `tools/ranked-host` (new) | Service units, release switching, backup and local rehearsal scripts |
| `docs`, `research` | Operator instructions, acceptance and trust assumptions |

Work from the repo root. Run `dotnet restore PrecisionArena.sln --locked-mode`. For the focused commands below, `$U = 'tests/Server.Tests'` and `$I = 'tests/Ranked.IntegrationTests'`. Require a nonzero test count and zero failures on green runs. The snippets are assertion excerpts. Reuse the surrounding fixtures, private temporary paths and bounded waits. Expand path abbreviations and braces. Each commit uses `git add -- <task files>`, `git diff --cached --check -- <task files>` and `git commit -m "<listed message>" -- <task files>`.

## A. Prove the server and game locally

### Task 1. Require Steam OK for admission and continued play

**Files** · Modify `S/Identity/SteamIdentityVerifier.cs`, `S/Program.cs`, `U/SteamIdentityVerifierTests.cs` and `I/HandshakeTests.cs`.

**Interfaces** · Keep `ISteamGameServerApi.AuthResponse` and `IIdentityVerifier.VerifyAsync`. Produce `SteamIdentityVerifier(ISteamGameServerApi api, ILogger<SteamIdentityVerifier> logger)`. The native startup call still uses `SteamIdentityVerifier.SpacewarAppId`.

- [ ] **1. Pin both verdicts.** Replace `No_license_is_accepted_on_app_480` with `No_license_or_expiry_rejects_pending` using the default `Rig`. Add `Expiry_after_OK_withdraws_once`. Use the existing test pump.

```csharp
// No_license_or_expiry_rejects_pending
var pending = rig.Verify();
rig.Verifier.Pump();
rig.Respond(Id, SteamAuthResponse.NoLicenseOrExpired);
Assert.Equal(IdentityVerdict.Rejected, (await pending).Verdict);
Assert.Null((await pending).Session);
Assert.Equal(new[] { Id }, rig.Fake.Ends);

// Expiry_after_OK_withdraws_once, fresh rig
var accepted = await rig.Accept();
rig.Respond(Id, SteamAuthResponse.NoLicenseOrExpired);
rig.Respond(Id, SteamAuthResponse.NoLicenseOrExpired);
Assert.False(accepted.Lease.IsCurrent);
Assert.Equal(new[] { "NoLicenseOrExpired" }, rig.Withdrawn);
Assert.Equal(new[] { Id }, rig.Fake.Ends);
```

- [ ] **2. Check red.** `dotnet test $U --filter FullyQualifiedName~SteamIdentityVerifierTests` must expose the accepted verdict and still-current lease.
- [ ] **3. Fix one decision.** In `OnAuthResponse` set `bool ok = response == SteamAuthResponse.Ok;` for both paths. Remove the unused app ID field, constructor parameter and rig parameter. Replace the alternate-app case with `Non_OK_rejects(SteamAuthResponse response)` covering `Other` and `AuthTicketCanceled`. Update both constructor callers. Preserve cancellation, late callbacks, Steam disconnect and replacement semantics.
- [ ] **4. Check the wire.** Parameterize the existing withdrawal test over `AuthTicketCanceled` and `NoLicenseOrExpired`. Assert `Assert.Equal("steamInvalid", ended.AbortReason)` followed by `authFailed`. Reuse `Lookup_runs_after_verification_before_welcome` for `Assert.Equal(0, store.CheckIns)` after rejection.
- [ ] **5. Verify and commit.** Rerun step 2 and `dotnet test $I --filter FullyQualifiedName~HandshakeTests`. Require passing timeout, wrong-key, version and withdrawal cases. Commit `fix(ranked): require an affirmative Steam ticket response everywhere`.

### Task 2. Count TCP connections before TLS

**Files** · Create `S/Connections/TcpAdmission.cs` and `U/TcpAdmissionTests.cs`. Modify `S/{RankedServerHost.cs,RankedServerOptions.cs,appsettings.json}`, `U/RankedServerOptionsTests.cs` and `I/LimitsTests.cs`.

**Interfaces** · One `internal sealed class TcpAdmission(int maximum, int perAddress)` per host. `IDisposable? TryAcquire(IPAddress? peer)` returns a lease or null. Keep `ConnectionRegistry` responsible for upgraded player admission.

- [ ] **1. Pin defaults and ownership.** Add integer options `MaxTcpConnections=96`, `MaxTcpConnectionsPerAddress=8` and `TlsHandshakeTimeoutMs=10000` to both arrays in `RankedServerOptionsTests`. Add `Mapped_and_native_IPs_share_a_slot` and `Global_limit_is_atomic`. For the latter hold concurrent winners at a barrier until all attempts finish.

```csharp
var gate = new TcpAdmission(2, 1);
var first = Assert.IsAssignableFrom<IDisposable>(gate.TryAcquire(IPAddress.Loopback));
Assert.Null(gate.TryAcquire(IPAddress.Loopback.MapToIPv6()));
using var unknown = gate.TryAcquire(null);
Assert.NotNull(unknown);
Assert.Null(gate.TryAcquire(IPAddress.Parse("127.0.0.2")));
first.Dispose();
using var next = gate.TryAcquire(IPAddress.Loopback);
Assert.NotNull(next);
first.Dispose();
Assert.Null(gate.TryAcquire(IPAddress.Loopback));
// Global_limit_is_atomic, 16 distinct peers, maximum 8
Assert.Equal(8, leases.Count(x => x != null));
```

- [ ] **2. Check red.** `dotnet test $U --filter "FullyQualifiedName~TcpAdmission|FullyQualifiedName~RankedServerOptions"` should report absent types or settings.
- [ ] **3. Bound the listener.** Validate positive settings at host construction. Under one lock normalize mapped IPv4, put unknown peers in one bucket, check both caps before inserting, and remove zero counts on idempotent disposal. In `RankedServerHost.Build` register connection middleware **before** `UseHttps`. Read the socket peer, abort excess immediately and hold the lease with `using` across the entire awaited pipeline. Set HTTPS handshake timeout from the option and Kestrel request-header and idle HTTP timeouts to 15 s. Keep WebSocket 4/IP, 64 total, 32 rounds and UDP limits unchanged.
- [ ] **4. Prove ordering and cleanup.** In `Tcp_cap_precedes_TLS_and_recovers` use `TestServer.StartAsync` on loopback with one TCP slot and a short test handshake timeout. Hold the first connection through upgrade and sign-in. The next must close before certificate delivery, with `Assert.Equal(1, server.Verifier.Calls)` after only the first signs in. Dispose the first. Repeat with a pending handshake and sign in successfully after timeout. Use a bounded probe and also verify slot recovery on cancellation and failed upgrade. Keep the existing fifth-WebSocket `busy` test green.
- [ ] **5. Verify and commit.** Rerun step 2 and `dotnet test $I --filter FullyQualifiedName~LimitsTests`. Require all cases passing. Commit `feat(server): bound TCP admission before TLS`.

### Task 3. Verify both players’ views and isolate interruptions

**Files** · Extend `I/FullRoundTests.cs` only. This adds regression coverage for existing behavior.

**Interfaces** · Reuse `PlayAndStopAsync(string path)`, `TestServer`, `RankedBot`, `RawRankedClient` and `LeaderboardClient`. Extract test-only `static async Task<BoardReply> ReadAsync(LeaderboardClient board, ulong[]? friends)` from the restart test's five-second pump loop.

- [ ] **1. Check the baseline.** `dotnet test $I --filter FullyQualifiedName~FullRoundTests` should pass both existing cases. Reuse their completions instead of adding more full-length rounds for ranking.
- [ ] **2. Check reciprocal Friends results.** Extend `Committed_best_survives_restart`. After reopening, take turns signing in as each account. Query Top with null and Friends with the other ID. For each caller, derive `own` and `other` from the same settled Top result.

```csharp
Assert.Equal(2, top.Entries.Length);
Assert.Equal(own, friends.YourEntry);
Assert.Equal(other, Assert.Single(friends.Entries));
Assert.Equal(own.Rank, welcome.Best!.Rank);
Assert.Equal(own.Score, welcome.Best.Score);
```

- [ ] **3. Exercise concurrent isolation.** In `Withdrawal_leaves_the_other_round_playable` start a raw round for `Player` and a channel bot for `OtherPlayer`. Wait for `server.RunningRounds == 2` with a deadline, withdraw the first using `server.Verifier.Withdraw(Player, "NoLicenseOrExpired")` and await both outcomes. Use the existing 150 s test timeout.

```csharp
Assert.Equal("steamInvalid", ended.AbortReason);
Assert.Null(ended.Rank);
Assert.Equal("completed", survivor.Result.Terminal);
Assert.NotEqual(ended.RoundId, survivor.Result.RoundId);
Assert.Equal(2, server.Store.Snapshot().Count);
Assert.Empty(StoredRounds.AuditFailures(server.Store));
```

- [ ] **4. Verify and commit.** Rerun step 1 plus `dotnet test $I --filter "FullyQualifiedName~RankedGameTests|FullyQualifiedName~SaveDeliveryTests"`. Preserve lost-acknowledgement and restart checks. Investigate failures before changing production code. Commit `test(ranked): prove friends see the same board and independent outcomes`.

### Task 4. Produce a hosted Windows zip without replacing local packages

**Files** · Modify `tools/{package_playtest.ps1,test_ranked_package.ps1}` and `tools/playtest/README.md`. Create `tools/playtest/RankedEndpoint.ps1`.

**Interfaces** · `pwsh tools/package_playtest.ps1 -Ranked -Hosted -BuildId $build -ServerHost $dns -ServerPort 7443 -ServerPin $pin`. The helper `Assert-RankedEndpoint([object]$Endpoint,[string]$ServerHost,[int]$ServerPort,[string]$ServerPin,[string]$BuildId,[switch]$Hosted)` throws on disagreement. The harness already copies `tools/playtest`.

- [ ] **1. Exercise a third archive.** In the disposable package rehearsal give `Get-RehearsalArchive` an expected host defaulting to `127.0.0.1`. Produce a hosted zip for `arena.example.test`, replace it once with `-Force`, and compare saved hashes of both other zips. Add `-Hosted` without `-Ranked` and hosted loopback cases. Directly test the helper on altered host, port, pin and build ID, requiring each to throw.

```powershell
if ($endpoint.host -cne 'arena.example.test' -or $endpoint.port -ne 7443) { throw 'Wrong hosted endpoint' }
if ($guide -match 'start the matching server' -or $guide -notmatch 'Friends') { throw 'Wrong guide' }
if ($localHash -ne (Get-FileHash -LiteralPath $rankedPath).Hash) { throw 'Local zip changed' }
if ($practiceHash -ne (Get-FileHash -LiteralPath $practicePath).Hash) { throw 'Practice zip changed' }
```

- [ ] **2. Check red.** Use `$build` from a clean preserved Release and `$pin = 'a' * 64` for the offline fixture only. With `PRECISION_ARENA_STEAMWORKS` set, run `pwsh tools/test_ranked_package.ps1 -BuildId $build -ServerPin $pin`. Expect unknown `-Hosted`. The fixture never needs a public server.
- [ ] **3. Package independently.** Use `artifacts/hosted-playtest/<buildId>/PrecisionArena-Hosted-<sha7>.zip`. Dot-source the helper from `tools/playtest` in both scripts. Keep DevTools validation and compare all four fields from the finished zip with the helper before publication. Reject localhost, loopback IPs and wildcard addresses for hosted mode. Keep existing output paths, checksum, launch and 220-character extraction checks. Explain checksum verification, extraction, Steam sign-in, Play, Refresh, Friends, visible standings and retained data in the hosted guide. Leave the local and practice instructions intact.
- [ ] **4. Verify and commit.** Require `RANKED REHEARSAL PASS` from step 2 and zero failures from `dotnet test tests/DevTools.Tests --filter FullyQualifiedName~RankedPackageTests`. Commit `feat(playtest): validate and package the hosted ranked client separately`.

## B. Prepare a restorable Linux release

### Task 5. Distinguish first setup from restart

**Files** · Modify `S/{Program.cs,RankedServerOptions.cs,appsettings.json,Storage/RankedDatabase.cs}`, `U/RankedDatabaseTests.cs` and `docs/ranked-admin.md`.

**Interfaces** · Add `bool RequireExistingDatabase` default false for existing development workflows. Keep `public void Initialize()` and add `public void InitializeExisting()` to `RankedDatabase`. The hosted service always sets `Ranked__RequireExistingDatabase=true`.

- [ ] **1. Cover data loss at startup.** In `Existing_only_never_bootstraps` use a new private temporary path and assert the following. Add an unrecognized schema fixture and a successful reopen of an initialized database with a saved best.

```csharp
Assert.Throws<FileNotFoundException>(database.InitializeExisting);
Assert.False(File.Exists(path));
File.WriteAllBytes(path, []);
Assert.Throws<InvalidDataException>(database.InitializeExisting);
Assert.Equal(0L, new FileInfo(path).Length);
```

- [ ] **2. Check red.** `dotnet test $U --filter FullyQualifiedName~RankedDatabaseTests` should fail on the missing method.
- [ ] **3. Reuse validation.** Under the existing maintenance lease, select the startup method in `Program.cs` before Steam or listeners. In existing-only mode open via `Open(readOnly: false)`, which validates the recognized schema without creating a file. Share the subsequent `RankedSchema.Initialize` and WAL setup with ordinary startup. Keep admin commands and default initialization intact. Document that a valid initialized board with zero players may reopen.
- [ ] **4. Verify and commit.** Rerun step 2 and `dotnet test $U --filter FullyQualifiedName~AdminInspectionTests`. Require no creation or mutation on refusal and retained records on reopen. Commit `fix(server): refuse to recreate a missing hosted board`.

### Task 6. Build a matched release and define the service

**Files** · Create `tools/{deploy_ranked.ps1,test_ranked_deploy.ps1}`, `H/precisionarena.service`, `H/test-service.sh` and `docs/ranked-server-runbook.md`. Update `research/threat_model.md`.

**Interfaces** · `pwsh tools/deploy_ranked.ps1 -BuildId $build -PublishOnly` produces `artifacts/ranked-server/<buildId>/` with a self-contained `payload/` and `release.json` recording `buildId`, `commit` and the relative path and SHA-256 for every payload file. No SSH in this mode. `bash tools/ranked-host/test-service.sh <publish-directory>` uses a disposable Linux directory.

- [ ] **1. Test the release boundary.** Make `test_ranked_deploy.ps1 -BuildId $build` exercise missing or dirty baseline, wrong full commit, missing or changed Linux native, modified payload and repeated identical publish. Invoke `-PublishOnly` with SSH and copy commands replaced by failing test doubles.

```powershell
if ($manifest.commit -cne (git rev-parse HEAD) -or $manifest.buildId -cne $build) { throw 'Mismatched release' }
if ($remoteCalls -ne 0) { throw 'Unexpected network deployment' }
if ($corruptStageExit -eq 0) { throw 'Damaged release accepted' }
```

- [ ] **2. Check red.** `pwsh tools/test_ranked_deploy.ps1 -BuildId $build` must detect the absent deployment command. Use a disposable clean fixture for Git state tests. Never mutate a preserved baseline.
- [ ] **3. Publish.** Follow `tools/network_gate.ps1` for the isolated RID restore. Publish `S/PrecisionArena.Server.csproj` with `-c Release -r linux-x64 --self-contained`. Match the preserved clean export’s full commit, report and checksum. Verify Valve files against [the manifest](../../toolchain-manifest.md). The existing `tools/steamworks/Steamworks.Natives.targets` can copy both platforms. Exclude `steam_api64.dll` from this Linux staging directory before recording the inventory. Preserve `libsteam_api.so` and the managed and Linux runtime dependencies. Exclude local secrets. Verify an existing release before reuse. Reject conflicting bytes for the same ID. Keep tracked lock files unchanged.
- [ ] **4. Define systemd behavior.** Use service user `precisionarena` with a real home, `/opt/precisionarena/current/PrecisionArena.Server`, private `/etc/precisionarena/ranked.env`, `/var/lib/precisionarena/ranked.sqlite` and `/etc/precisionarena/ranked.pfx`. Require the existing store in the unit, `UMask=0077`, `TimeoutStopSec=120s`, restart on failure with bounded retries and boot enablement. Retain the 70 s drain plus 15 s margin and 1 GiB disk reserve.
- [ ] **5. Specify provisioning.** Give the operator a preflight check for provider, region, both players’ IPv4 reachability and cost against the 1 vCPU, 1 GB Ubuntu LTS, $5–10/month target. Cover operator-only SSH, outbound Steam, SteamCMD app 1007 and the verified `~/.steam/sdk64/steamclient.so`, a new ECDSA P-256 PFX and lowercase SHA-256 SPKI pin. Never rotate an existing key on upgrade. Only first setup runs once on loopback as the service user with normal initialization, then drains and validates the fresh store. Keep game ingress closed during setup. Defer IPv6 until both address policies are defined. Cover shared test tickets, forwarded builds, users behind one IP, resource limits, replay privacy and residual denial-of-service risk in the Phase 2 threat model.
- [ ] **6. Verify and commit.** Rerun step 2 on a matching clean candidate. In Ubuntu run `bash tools/ranked-host/test-service.sh "$publish"`. Check the staged unit with `systemd-analyze verify` using fixture paths. Missing or empty databases must exit 1 before Steam, with no reset. Verify command exit codes and artifact checksums. Commit `feat(ops): publish matched Linux releases and guard service startup`.

### Task 7. Back up and restore without reversing moderation

**Files** · Create `H/{backup.sh,precisionarena-backup.service,precisionarena-backup.timer,test-backup.sh}`. Extend `docs/ranked-server-runbook.md` and `docs/ranked-admin.md`.

**Interfaces** · `backup.sh <server-binary> <backup-directory>` inherits `Ranked__DatabasePath`, returns the new verified snapshot path on success and exits nonzero on failure. The operator maintains a protected off-host list of snapshot IDs and restore status only.

- [ ] **1. Test rotation in isolation.** `test-backup.sh` takes a server binary and a disposable initialized database. Test a successful fifteenth copy, a failing sixteenth, an unrelated file and an interrupted copy. Compare the sorted file list before and after failure.

```bash
test "$verified_count" -eq 14
test "$failure_status" -ne 0
test "$before_failure" = "$after_failure"
test -f "$unrelated_file"
test -f "$partial_file"
```

- [ ] **2. Check red.** `bash tools/ranked-host/test-backup.sh "$server" "$fixture"` must report the missing helper. Run against a temporary copy only.
- [ ] **3. Schedule verified copies.** Run daily as the service user in a restricted directory outside releases. Serialize timer and manual runs. Call `admin backup <unique-path>`, require verified publication and only then prune the helper’s own completed snapshots to 14. Never publish partial files, overwrite a destination or prune on failure. Surface failures and disk warnings in the journal.
- [ ] **4. Rehearse recovery.** Document protected off-host transfer and integrity checks. Follow [ranked administration](../../ranked-admin.md) to restore into an empty private directory. Require matching `admin stats` and `admin verify all` with `failed=0`. Preserve the old store and sidecars together. Record the possible loss of post-snapshot scores.
- [ ] **5. Exercise a moderation change.** On disposable data suspend older restore entries before a block, unblock, invalidation, undo or confirmed erasure. For erasure drain and preview again first. Simulate a failed post-change copy. Require `eligible_restore_count == 0` until a new off-host copy verifies. Retire older snapshots and remove pre-erasure copies in both locations. Never restore an earlier snapshot on ambiguous status. Document the manual steps and repeat after an interruption.
- [ ] **6. Verify and commit.** Rerun step 2 and check both timer units with `systemd-analyze verify` in the Linux fixture. Require rotation, failed-copy preservation and a successful isolated restore. Commit `feat(ops): schedule verified backups and rehearse recovery`.

### Task 8. Stage and switch releases with rollback

**Files** · Modify `tools/{deploy_ranked.ps1,test_ranked_deploy.ps1}` and `docs/ranked-server-runbook.md`. Create `H/{release.sh,test-release.sh}`.

**Interfaces** · Add `pwsh tools/deploy_ranked.ps1 -BuildId $build -Stage -SshTarget $target` as the alternative to `-PublishOnly`. Stage over SSH only. On the host the operator runs `release.sh verify|activate|rollback <buildId>` against `/opt/precisionarena/releases/<buildId>`. Keep activation separate from copying.

- [ ] **1. Simulate failures.** Use a temporary release root and fake service controls in `test-release.sh`. Cover corrupt upload, repeated staging, backup failure, stop timeout, a failed candidate with and without a compatible previous release, and unchanged data and key paths.

```bash
test "$unchanged_after_bad_stage" = "$prior"
test "$activations_after_failed_stop" -eq 0
test "$rollback_target" = "$last_compatible"
test "$initial_failure_state" = offline
```

- [ ] **2. Check red.** `bash tools/ranked-host/test-release.sh` must identify the absent release switch. No system service or remote host participates.
- [ ] **3. Stage safely.** Require a checked build ID, explicit SSH target and verified host key. Transfer to a fresh private staging directory, verify its `release.json` and every payload file against the local release, set Linux executable permissions and publish by rename. Point `current` at the selected release’s `payload/` during activation only. Reject conflicting existing releases. Never copy a database, operator environment, certificate or development config.
- [ ] **4. Switch once.** Serialize changes. Restrict new access to the operator, finish the backup, drain the previous service and wait for exit before atomically switching `current`. Keep one writer and stable paths. For first setup use Task 6's isolated initialization. Check stats, both listeners, Steam logon and actual pinned operator sign-in. Keep access restricted pending those checks. Record the last successful release ID after successful sign-in. Revert failed activation only to a verified, schema-compatible, OK-only release. Without one, remain offline. Document manual rollback for a failed sign-in and repackaging after a key change.
- [ ] **5. Verify and commit.** Run step 2 and Task 6's offline PowerShell harness with simulated staging. Require no activation on copy or failed stop, no downgrade to the pre-OK build and all fixtures intact. Commit `feat(ops): stage and switch verified ranked releases over SSH`.

## C. Prove the first live session

### Task 9. Record separate release and internet acceptance

**Files** · Modify `docs/phase_2_test_checklist.md`, `docs/ranked-server-runbook.md` and `tools/playtest/README.md`.

**Interfaces** · Use the checked archive, server inventory and runbook from Tasks 4–8. The checklist is the record of observed outcomes. All L rows start unchecked. Preserve the earlier S and G results.

- [ ] **1. Confirm the evidence gap.** `git grep -n 'L1' -- docs/phase_2_test_checklist.md` should return no live acceptance row on the base. Add these rows with actions, pass conditions and blank evidence cells.

| Row | Verification and required outcome |
| --- | --- |
| L1 · Candidate | From one clean commit run `pwsh tools/test.ps1`, the Linux job commands in `.github/workflows/ci.yml`, `pwsh tools/smoke.ps1` and `pwsh tools/export_windows.ps1 -Configuration Debug` then `-Configuration Release -Preserve`. Require zero failures, `SMOKE PASS` and passing export reports. Read `$build` from `artifacts/windows-x64-release.build-info.json`. Repeat the package, deploy and Bash rehearsals. |
| L2 · Operator | On disposable data check wrong key, server down, Steam closed, Steam unavailable, blocks, withdrawal, failed update, shutdown during a round, restart and restore. New starts stop during drain. A timely completion persists. Complete S2, S3, S5, S10–12 and G1–7 only with their own evidence. Leave the unlicensed S8 case open unless observed. |
| L3 · Endpoint | With owner authorization, confirm the selected host and any DNS A record, ports TCP and UDP 7443, advertised UDP port, release commit and public pin. Set `$dns` and `$pin` from the actual host and its verified public key, never the fixture. Run Task 4 for that endpoint. Require `PLAYTEST PASS`, the checked zip checksum, an operator sign-in and a fresh board. Close access on readiness failure. |
| L4 · Internet | Once sharing is authorized, use the same zip on two Windows PCs on different networks. Use different accounts in each other's first 250 queried immediate friends. Stagger starts to overlap. Both players hit targets and receive official results. Verify the remote friend's `channel` transport. Separately confirm a counted `wss` result with UDP unavailable before binding. |
| L5 · Compare | After both saves refresh **Top 100** and **Friends**. Compare scores, misses, global ranks and personal summaries. Friends excludes self. Show a lower retry keeping the best, then an improvement. Play while one friend is offline. Reconnect after a clean server restart, confirm both bests, unchanged practice history and `admin verify all` with zero failures. |
| L6 · Isolation | On a separately configured disposable board, drop one active connection and let the other finish. Verify one abort, one completion and both replays. Separately lose a completion acknowledgement. Expect an unconfirmed result, reconnect without resubmission, and verify at most one stored round for that ID. |

- [ ] **2. Check the checklist.** `git grep -nE 'L[1-6]' -- docs/phase_2_test_checklist.md` must find all six distinct rows. Cross-link the runbook and package guide. Record only build ID, checksum, date, transport, approximate ping, stalls or input symptoms, anonymized score comparisons and verification totals.
- [ ] **3. Commit the unchecked checklist.** `docs(ranked): separate release rehearsal from live Steam acceptance`. Build and test the clean candidate after committing. Documentation and automated results cannot establish L4 or L5.
- [ ] **4. Collect evidence when authorized.** Run L1 locally first. Complete each subsequent row when its actual environment is available. Keep bots and destructive checks off the human board. Pause rollout for unexplained sign-in or standings differences, failed replay checks or unverified releases. Commit only observed, redacted outcomes as `docs(ranked): record live Steam acceptance evidence`.
