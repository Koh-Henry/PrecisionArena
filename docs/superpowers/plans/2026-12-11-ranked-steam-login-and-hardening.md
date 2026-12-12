# Ranked Steam Login and Server Hardening Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The ranked server signs players in with real Steam session tickets, fails closed, and enforces the foundation spec's remaining limits; a dev command-line client proves real sign-in end to end before the game screens exist.

**Architecture:**
- **Server:** a `SteamIdentityVerifier` owns one pump thread, and every Steam game-server call runs on it, through a small `ISteamGameServerApi` seam that unit tests fake. A server-wide `ConnectionRegistry<T>` holds the connection caps, one login per Steam ID, the round cap and the shutdown drain. A `MessageRateLimiter` per connection enforces the rates.
- **Game side:** Steamworks.NET goes in a new `shared/ClientCore.Steam` project that nothing in the game references yet. The network gate's bot moves to a small library, so the new `tools/RankedDevClient` can play a round with a real Steam identity.

**Tech Stack:**
- .NET 10 (SDK 10.0.403), ASP.NET Core Kestrel, xUnit 2.9.3
- Steamworks.NET (`Steamworks.NET.AnyCPU`, pinned by Task 1) and Steamworks SDK 1.65 native files
- BouncyCastle.Cryptography 2.7.0 (existing)

**Spec:** `docs/superpowers/specs/2026-12-11-ranked-steam-login-and-hardening-design.md` (read it with this plan). It builds on `docs/superpowers/specs/2026-11-27-ranked-foundation-design.md` and `docs/superpowers/specs/2026-11-29-ranked-round-channel-design.md`.

## Global Constraints

- **Toolchain:**
  - .NET SDK 10.0.403 (`global.json`, `rollForward: disable`), target `net10.0`.
  - `Directory.Build.props` applies: Nullable on, ImplicitUsings off, TreatWarningsAsErrors, .NET analyzers.
- **Steam:**
  - App ID 480 (Spacewar).
  - A ticket names no recipient.
  - On App ID 480 only, `NoLicenseOrExpired` counts as accepted.
- **Protocol and shared code:**
  - The protocol version stays 2. No existing DTO shape changes, and every golden fixture in `tests/fixtures/golden_rounds/` passes untouched.
  - Shared code stays engine-free. `ClientCore`, `Protocol`, `Simulation`, `client/` and `server/PrecisionArena.Ranked` never reference Steamworks.NET or `ClientCore.Steam`.
- **Limits (defaults, all in `RankedServerOptions`):**

  | Limit | Default |
  |---|---|
  | Connections | 64, and 4 per IP address, counting connections still signing in |
  | Rounds running at once | 32 |
  | Message rate | 40 messages/s per connection |
  | Shot rate | 20 shots/s per connection |
  | Shots per round | 1,500 |
  | Shutdown drain | 70,000 ms |
  | Stats log | every 60,000 ms |
  | Unverified channel datagrams | 10 per second per IP address |
  | Hello | within 5,000 ms (existing) |
  | Steam's answer | within 10,000 ms (existing) |

- **Error codes:**
  - Rate breaches send `rateLimited`.
  - Over a connection cap: `busy` (or `serverShutdown` while draining).
  - `replaced`, `blocked` and `authFailed` as the spec says.
- **Abort reasons:** `authFailed` (withdrawal) → `SteamInvalid`; `replaced` → `Replaced`; `rateLimited` → `ProtocolViolation`.
- **No way to skip Steam:** no config, flag or environment variable lets the server skip Steam. The only `IIdentityVerifier` in the server assembly is `SteamIdentityVerifier`, and fakes live in test assemblies only.
- **Installs and downloads:** nothing is installed or downloaded without the owner's go-ahead. That covers the Steamworks SDK, SteamCMD (on Windows or in WSL) and app 1007.
- **Steam's native files** are never committed. They're found through the user environment variable `PRECISION_ARENA_STEAMWORKS`, which points at the SDK's `redistributable_bin` folder. Their source, version and SHA-256 go in `docs/toolchain-manifest.md`.
- **Logs** never contain a ticket, a private key or a round key.
- **Lock files:** projects with a direct `PackageReference` keep `RestorePackagesWithLockFile`, and the changed `packages.lock.json` files are committed. `tools/test.ps1` restores with `--locked-mode`.
- **Commits:**
  - Small, in Conventional Commits form: `type: lowercase imperative summary`, no period.
  - No AI attribution of any kind, and the repo's configured git identity only.
- **Test names** follow the repo's style, a sentence with underscores (`A_rejected_ticket_closes_with_authFailed`).

## Review Focus

These five failure modes come from the spec, but no ordinary test touches them. Each line names the task whose tests pin it.

1. **A late Steam answer or withdrawal racing a close.** The connection closes while Steam's answer is in flight, or a withdrawal arrives as it closes. Expected: no Steam session stays open, nothing throws, and nothing is reported twice. (Task 2 and Task 3 tests.)
2. **Disposing a session under the connection's lock while the pump thread calls back into it.** Expected: no deadlock, because `Dispose` only queues work for the pump and never waits for it. (Task 3: `Disposing_a_session_never_waits_for_the_pump`.)
3. **An honest burst after a channel stall** (many messages with nearly the same arrival time), and arrival times that go backwards between the WSS and channel threads. Expected: not limited. (Task 11: `Forty_messages_in_one_instant_pass_and_the_41st_fails`, `An_arrival_earlier_than_the_last_counts_as_the_last`.)
4. **A round on the channel when shutdown starts.** Expected: it keeps its channel and plays on until it ends or the drain runs out. (Task 12: `A_round_on_the_channel_plays_on_during_the_drain`.)
5. **A sign-in in the seconds before the server's Steam logon completes.** Expected: refused with `authFailed` (login service unavailable), and accepted once Steam has logged on, without a restart. (Task 3: `Verifications_while_logged_off_are_unavailable_and_succeed_after_logon`.)

---

### Task 1: The Steam check (stop point)

A throwaway spike that settles the spec's nine Steam check items before anything is built on Steamworks.NET. Nothing in it is production code. It lives outside the solution, like the other research spikes.

**Files:**
- Create: `research/spikes/steam_check/SteamCheck.csproj` (console app, `net10.0`, not in `PrecisionArena.sln`, no lock file)
- Create: `research/spikes/steam_check/Program.cs`, with modes `client` (start Steam, get a ticket naming no recipient, print the Steam ID and the ticket as hex) and `server <ticketHex> <steamId>` (game server in authentication mode, anonymous logon, `SetAdvertiseServerActive(false)`, `BeginAuthSession`, print every callback)
- Create: `research/spikes/steam_check/steam_appid.txt` containing `480`
- Create: `research/steam_check.md` (the findings: one section per item below)

**Interfaces:**
- Consumes: nothing.
- Produces, for Tasks 4, 8 and 10:
  - the pinned package id and version, plus how its native library is resolved on Windows and Linux
  - the exact Steamworks.NET calls that worked, for start-up, tickets, game-server init and callbacks
  - the facts in items 5–9, all recorded in `research/steam_check.md`

- [ ] **Step 1: Ask the owner for the native files.**
  - Ask the owner to download the Steamworks SDK 1.65 zip from partner.steamgames.com. It needs their Steam login.
  - They unpack it outside the repo and set the user environment variable `PRECISION_ARENA_STEAMWORKS` to its `sdk/redistributable_bin` folder.
  - Record the zip's SHA-256 and the SHA-256 of `win64/steam_api64.dll` and `linux64/libsteam_api.so`.
- [ ] **Step 2: Item 1, the package.** On nuget.org and the Steamworks.NET GitHub repo, check that `Steamworks.NET.AnyCPU` is published by the Steamworks.NET project (rlabrecque) and which version matches SDK 1.65. Record the package id and version, and add it to `SteamCheck.csproj` with an exact version (`[x.y.z]`).
- [ ] **Step 3: Items 3 and 9, Windows, on the account's first Spacewar run.** Build `SteamCheck` with warnings as errors, then copy `steam_api64.dll` from `PRECISION_ARENA_STEAMWORKS` into its output.
  - **This must be the first time anything starts Steam as App ID 480 on the owner's account.** The owner's account has never run Spacewar (owner, 2026-12-11), so this run is item 9's only clean check.
  - Run `client` with the owner's Steam running. In a second console on the same PC, run `server` first with a copy of the ticket that has one byte flipped, then with the genuine ticket.
  - Record both answers under item 9: the corrupted ticket must be refused, and the genuine ticket's answer is recorded exactly (`k_EAuthSessionResponseOK` or `NoLicenseOrExpired`).
  - Expected for item 3: the genuine ticket is accepted (OK, or "no license" per item 9) for the owner's Steam ID.
  - Record whether the game server needed SteamCMD's redistributable files (`steamclient64.dll`, `tier0_s64.dll`, `vstdlib_s64.dll`) or loaded the installed Steam client's.
- [ ] **Step 4: Item 5, tickets.**
  - Record whether a ticket is accepted when it's used before `GetAuthSessionTicketResponse_t` arrives.
  - Record how a ticket naming no recipient is requested with this package (for example a default `SteamNetworkingIdentity`).
  - Record whether the game server accepts that ticket. If Steam refuses it, **stop**.
- [ ] **Step 5: Items 6 and 8, a second ticket and a withdrawal.**
  - While the first auth session is open, run `client` again and pass the new ticket to the same server process (add a `server` sub-command that reads further tickets from stdin). Record what `BeginAuthSession` returns, and what happens to the first session after `EndAuthSession` plus a second `BeginAuthSession`.
  - Then quit Steam on the client side. Record which `ValidateAuthTicketResponse` arrives for the open session, and after how long.
- [ ] **Step 6: Item 7, ports.** While the server runs, list its sockets (`Get-NetUDPEndpoint -OwningProcess`, `Get-NetTCPConnection -OwningProcess`). Expected: no listening port of its own when the query port is `MASTERSERVERUPDATERPORT_USEGAMESOCKETSHARE`. Record the outbound endpoints Steam uses.
- [ ] **Step 7: Item 4, Linux.**
  - Ask the owner before installing SteamCMD in WSL Ubuntu and running `app_update 1007` there.
  - Publish `SteamCheck` for `linux-x64` and copy `linux64/libsteam_api.so` next to it. Place `steamclient.so` where the game server looks for it (`~/.steam/sdk64/`).
  - Run `server` in WSL with a ticket from the Windows `client`. Expected: OK.
- [ ] **Step 8: Item 9, accounts without Spacewar.** Recorded in Step 3. If the genuine ticket's answer was `NoLicenseOrExpired`, the "no license" rule counts as proven only if the corrupted ticket was refused there.
- [ ] **Step 9: The stop rule.** If item 1, 3 or 4 failed, or Steam refused a no-recipient ticket (item 5), or item 9 shows that "no license" doesn't prove the Steam ID: **stop**. Report to the owner with `research/steam_check.md`. Facepunch.Steamworks is the fallback, and switching needs the owner's say. Otherwise continue.
- [ ] **Step 10: Commit.**

```bash
git add research/spikes/steam_check research/steam_check.md
git commit -m "docs: record the steam check for ranked sign-in"
```

---

### Task 2: The identity seam carries a session and a withdrawal

`IIdentityVerifier` changes so an accepted sign-in returns a session object, and the connection disposes that object to end the Steam session. A withdrawal is reported through a callback passed in. The connection stops abandoning a verification it timed out on. No Steam yet.

**Files:**
- Modify: `server/PrecisionArena.Server/Identity/IIdentityVerifier.cs`
- Modify: `server/PrecisionArena.Server/Identity/UnavailableIdentityVerifier.cs` (new signature; Task 4 deletes it)
- Modify: `server/PrecisionArena.Server/Connections/PlayerConnection.cs` (`VerifyAsync`, `AcceptLocked`, `EndSession`, `CloseReason`; `_accepted` becomes `_identitySession`)
- Modify: `tests/Ranked.TestSupport/FakeIdentityVerifier.cs`
- Modify: `tests/Server.Tests/ArchitectureTests.cs` (the fail-closed test's call)
- Test: `tests/Ranked.IntegrationTests/HandshakeTests.cs`

**Interfaces:**
- Consumes: nothing new.
- Produces:

```csharp
public enum IdentityVerdict { Accepted, Rejected, Unavailable }

/// <summary><see cref="Session"/> is set exactly when Accepted. Disposing it ends the Steam session; the second dispose does nothing.</summary>
public sealed record IdentityResult(IdentityVerdict Verdict, IDisposable? Session)
{
    public static IdentityResult Rejected { get; } = new(IdentityVerdict.Rejected, null);
    public static IdentityResult Unavailable { get; } = new(IdentityVerdict.Unavailable, null);
    public static IdentityResult Accepted(IDisposable session) => new(IdentityVerdict.Accepted, session);
}

public interface IIdentityVerifier
{
    /// <summary>
    /// Accepted only when the ticket proves the Steam ID; never throws for a bad ticket. A cancelled call leaves no Steam
    /// session open. <paramref name="withdrawn"/> is called at most once, only after Accepted and before the session is
    /// disposed, with Steam's reason, if Steam later withdraws the ticket.
    /// </summary>
    Task<IdentityResult> VerifyAsync(ulong steamId, ReadOnlyMemory<byte> ticket, Action<string> withdrawn, CancellationToken cancellationToken);
}
```

- **`FakeIdentityVerifier` gains:**
  - `void Withdraw(ulong steamId, string reason)`: calls the stored callback of that player's open session.
  - `IReadOnlyCollection<ulong> Ended`: Steam IDs whose session was disposed, once each.
  - `TimeSpan? AcceptAfter`: when set, verification ignores cancellation, waits that long and returns Accepted. This is for the late-accept tests.
  - It keeps `ForcedVerdict`, `Hang`, `Calls` and `TicketFor`.

- [ ] **Step 1: Write the failing integration tests** in `HandshakeTests.cs`:

```csharp
[Fact] public async Task A_withdrawn_sign_in_closes_with_authFailed_and_aborts_the_round_as_steamInvalid()
// sign in as 76561198000000001 with RawRankedClient, send startRound, await roundStarting;
// server.Verifier.Withdraw(76561198000000001, "AuthTicketCanceled");
Assert.Equal(RankedErrorCodes.AuthFailed, (await client.ReceiveAsync<ServerErrorMessage>(Timeout)).Code);
Assert.Equal("steamInvalid", server.Store.Snapshot().Single().Envelope.End.AbortReason);
Assert.Contains(76561198000000001UL, server.Verifier.Ended);

[Fact] public async Task An_accept_that_arrives_after_the_connection_closed_ends_its_session()
// Verifier.AcceptAfter = 500 ms; send hello, then dispose the client at once;
// within 3 s: Assert.Contains(steamId, server.Verifier.Ended)

[Fact] public async Task A_verification_that_times_out_ends_the_session_it_returns_late()
// configure VerifyTimeoutMs = 200; Verifier.AcceptAfter = 600 ms;
Assert.Equal(RankedErrorCodes.AuthFailed, (await client.ReceiveAsync<ServerErrorMessage>(Timeout)).Code);
// within 3 s: Assert.Contains(steamId, server.Verifier.Ended)

[Fact] public async Task A_signed_in_connection_ends_its_session_once_when_it_closes()
// sign in, dispose the client; within 3 s: Assert.Equal(1, server.Verifier.Ended.Count(id => id == steamId))
```

- [ ] **Step 2: Run them to make sure they fail.** Run `dotnet test tests/Ranked.IntegrationTests --filter "FullyQualifiedName~HandshakeTests"`. Expected: compile errors (`Withdraw`, `AcceptAfter` don't exist).
- [ ] **Step 3: Change the seam and the fake** to the shapes above. `UnavailableIdentityVerifier` returns `IdentityResult.Unavailable`.
- [ ] **Step 4: Change `PlayerConnection`.**
  - **Verifying:** `VerifyAsync` keeps the verifier's task and awaits it with `.WaitAsync(timeout.Token)`. On a timeout it attaches a continuation that disposes `t.Result.Session` if the task later succeeds.
  - **A result after leaving `Verifying`:** the session is disposed at once.
  - **Accepting:** `AcceptLocked` stores the session in `_identitySession`, and `EndSession` disposes it outside the lock.
  - **Withdrawal:** the `withdrawn` callback takes the lock and, while `Ready`, calls `FailLocked(RankedErrorCodes.AuthFailed, $"Steam withdrew the sign-in: {reason}")`.
  - **Abort reasons:** `CloseReason` gains `AuthFailed → RankedAbortReason.SteamInvalid`, `Replaced → RankedAbortReason.Replaced` and `RateLimited → RankedAbortReason.ProtocolViolation`.
- [ ] **Step 5: Run the ranked tests.** Run `dotnet test tests/Ranked.IntegrationTests` and `dotnet test tests/Server.Tests`. Expected: all pass, including every existing `HandshakeTests` case.
- [ ] **Step 6: Commit.**

```bash
git add server/PrecisionArena.Server tests/Ranked.TestSupport tests/Ranked.IntegrationTests tests/Server.Tests
git commit -m "feat: end a ranked sign-in's steam session however the connection closes"
```

---

### Task 3: `SteamIdentityVerifier` logic over a Steam seam

All of the verifier's rules, tested against a fake `ISteamGameServerApi` with the pump driven by hand. There's no real Steam here, so nothing native loads.

**Files:**
- Create: `server/PrecisionArena.Server/Identity/ISteamGameServerApi.cs`
- Create: `server/PrecisionArena.Server/Identity/SteamIdentityVerifier.cs`
- Test: `tests/Server.Tests/SteamIdentityVerifierTests.cs`, with a private `FakeSteamGameServerApi` in the same file

**Interfaces:**
- Consumes: `IIdentityVerifier` and `IdentityResult` (Task 2).
- Produces:

```csharp
public enum SteamBeginAuthResult { Ok, InvalidTicket, DuplicateRequest, InvalidVersion, GameMismatch, ExpiredTicket }

public enum SteamAuthResponse
{
    Ok, UserNotConnectedToSteam, NoLicenseOrExpired, VacBanned, LoggedInElsewhere, VacCheckTimedOut, AuthTicketCanceled,
    AuthTicketInvalidAlreadyUsed, AuthTicketInvalid, PublisherIssuedBan, AuthTicketNetworkIdentityFailure, Other,
}

/// <summary>The Steam game-server calls the verifier makes. Every member is used on the verifier's pump thread only.</summary>
public interface ISteamGameServerApi
{
    bool LoggedOn { get; }
    SteamBeginAuthResult BeginAuthSession(ReadOnlySpan<byte> ticket, ulong steamId);
    void EndAuthSession(ulong steamId);
    /// <summary>Runs Steam's callbacks; the events below are raised from inside it.</summary>
    void RunCallbacks();
    event Action<ulong, SteamAuthResponse>? AuthResponse;
    event Action<bool>? LogOnChanged;
}

public sealed class SteamIdentityVerifier : IIdentityVerifier, IDisposable
{
    public const uint SpacewarAppId = 480;
    public const int PumpIntervalMs = 10;
    public SteamIdentityVerifier(ISteamGameServerApi api, uint appId, ILogger<SteamIdentityVerifier> logger);
    /// <summary>Starts the pump thread, which calls <see cref="Pump"/> every <see cref="PumpIntervalMs"/>.</summary>
    public void Start();
    /// <summary>Runs queued work, then the api's callbacks. Public so tests drive it.</summary>
    public void Pump();
    public Task<IdentityResult> VerifyAsync(ulong steamId, ReadOnlyMemory<byte> ticket, Action<string> withdrawn, CancellationToken cancellationToken);
    /// <summary>Stops the pump thread and ends every open session.</summary>
    public void Dispose();
}
```

**Rules:**
- **Per Steam ID, there's at most one entry:** pending (begun, awaiting Steam's answer) or active (accepted).
- **A verify for a Steam ID with a pending entry** returns `Rejected` without calling Steam.
- **A verify for a Steam ID with an active entry** (a second sign-in) calls `BeginAuthSession`. On `DuplicateRequest` the verifier calls `EndAuthSession` and marks the active session superseded: its dispose does nothing, and it gets no withdrawal. Then it calls `BeginAuthSession` once more.
- **A response that isn't accepted** for a pending entry is `Rejected`, followed by `EndAuthSession`.
- **A response that isn't OK for an active entry** calls `withdrawn(response.ToString())` once, removes the entry and calls `EndAuthSession`.
- **`Dispose` of a session and cancellation** only queue work, so neither ever waits for the pump thread.

- [ ] **Step 1: Write the failing tests.** Each test builds `new SteamIdentityVerifier(fake, appId, NullLogger<SteamIdentityVerifier>.Instance)`, starts `VerifyAsync`, then calls `verifier.Pump()`. The fake raises events inside `RunCallbacks` from a queue the test fills.

```csharp
Verifications_while_logged_off_are_unavailable_and_succeed_after_logon
    // LoggedOn=false → Unavailable, fake.Begins is empty; then LogOnChanged(true) → next verify reaches Accepted
An_immediate_begin_failure_is_rejected_without_ending        // Begin→InvalidTicket: Rejected; fake.Ends empty
An_ok_response_is_accepted_with_a_session                    // Begin Ok, response Ok: Accepted, Session not null
A_failed_response_is_rejected_and_ended                      // response AuthTicketInvalid: Rejected; fake.Ends == [id]
No_license_is_accepted_on_app_480                            // appId 480, response NoLicenseOrExpired: Accepted
No_license_is_rejected_on_another_app                        // appId 12345: Rejected
A_cancelled_verification_ends_the_auth_session               // Begin Ok, cancel, Pump: task cancelled; fake.Ends == [id]
Disposing_the_session_ends_the_auth_session_once             // dispose twice, Pump: fake.Ends == [id]
Disposing_a_session_never_waits_for_the_pump                 // no Pump running: Dispose returns at once; End only after Pump
A_later_failed_response_withdraws_once_and_ends              // after Accepted, response LoggedInElsewhere:
                                                             // withdrawn reasons == ["LoggedInElsewhere"]; Ends == [id]; later Dispose adds no End
A_second_sign_in_while_one_is_pending_is_rejected_without_calling_steam   // fake.Begins.Count == 1
A_second_sign_in_supersedes_the_first_on_duplicate_request
    // Begin results queued [Ok, DuplicateRequest, Ok]; second verify Accepted; fake.Ends == [id] (from the supersede);
    // disposing the first session adds no End; a later LoggedInElsewhere withdraws only the second
A_refused_second_sign_in_leaves_the_first_session_superseded_but_its_connection_untouched
    // [Ok, DuplicateRequest, InvalidTicket]: second Rejected; first withdrawn never called
Losing_the_steam_connection_makes_pending_verifications_unavailable_and_ends_them
Responses_for_unknown_players_are_ignored
```

- [ ] **Step 2: Run them to make sure they fail.** Run `dotnet test tests/Server.Tests --filter "FullyQualifiedName~SteamIdentityVerifierTests"`. Expected: compile errors.
- [ ] **Step 3: Implement the seam and the verifier.** Use a `ConcurrentQueue<Action>` for work from other threads, and per-Steam-ID state touched only on the pump thread. Each result is a `TaskCompletionSource<IdentityResult>` created with `RunContinuationsAsynchronously`, so the pump never runs a connection's continuation inline.
- [ ] **Step 4: Run the tests.** Run `dotnet test tests/Server.Tests`. Expected: all pass.
- [ ] **Step 5: Commit.**

```bash
git add server/PrecisionArena.Server/Identity tests/Server.Tests/SteamIdentityVerifierTests.cs
git commit -m "feat: add the steam identity verifier behind a game-server seam"
```

---

### Task 4: The real Steam game server, wired into the server

**Files:**
- Create: `tools/steamworks/Steamworks.Natives.targets` (copies `$(PRECISION_ARENA_STEAMWORKS)/win64/steam_api64.dll` and `$(PRECISION_ARENA_STEAMWORKS)/linux64/libsteam_api.so` to the output when the variable is set and the file exists; it does nothing otherwise)
- Create: `server/PrecisionArena.Server/Identity/SteamworksGameServerApi.cs`
- Delete: `server/PrecisionArena.Server/Identity/UnavailableIdentityVerifier.cs`
- Modify: `server/PrecisionArena.Server/PrecisionArena.Server.csproj` (add `<PackageReference Include="Steamworks.NET.AnyCPU" Version="[2026.165.3]" ExcludeAssets="native" />`, import the targets; the owner accepted the fork's package on 2026-12-11)
- Modify: `server/PrecisionArena.Server/Program.cs`
- Modify: `tests/Server.Tests/ArchitectureTests.cs`
- Modify: every `packages.lock.json` the restore changes (Server, Server.Tests, Ranked.IntegrationTests and the others it reports)
- Modify: `docs/toolchain-manifest.md` (a "Steamworks" section: package id and version, SDK 1.65, the native files' source and SHA-256 from Task 1)
- Modify: `docs/decisions/0003-ranked-server-dotnet-round-channel.md` (under Decision, "Storage and Steam": the package actually pinned and why — a contributor's fork, accepted by the owner on 2026-12-11 — its bundled natives excluded, the natives' source, and a pointer to `research/steam_check.md`)

**Interfaces:**
- Consumes: `ISteamGameServerApi`, `SteamIdentityVerifier` (Task 3); the working calls from `research/steam_check.md` (Task 1).
- Produces:

```csharp
public sealed class SteamworksGameServerApi : ISteamGameServerApi, IDisposable
{
    /// <summary>
    /// Sets SteamAppId for this process (on Linux through libc's setenv, as the native libraries read it; SteamGameId was dropped in Task 4), starts the game server in authentication mode with the query port
    /// shared with the game socket, logs on anonymously and never advertises. False with a reason when Steam's library
    /// can't start (a missing native file included); it never throws for that.
    /// </summary>
    public static bool TryStart(uint appId, ushort gamePort, string version, out SteamworksGameServerApi? api, out string error);
}
```

- [ ] **Step 1: Write the failing architecture test**, replacing `The_only_identity_verifier_in_the_server_fails_closed`:

```csharp
[Fact]
public void The_only_identity_verifier_in_the_server_is_steams()
{
    var verifiers = typeof(IIdentityVerifier).Assembly.GetTypes()
        .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IIdentityVerifier).IsAssignableFrom(t))
        .ToList();
    Assert.Equal([typeof(SteamIdentityVerifier)], verifiers);
}
```

- [ ] **Step 2: Run it to make sure it fails.** Run `dotnet test tests/Server.Tests --filter "FullyQualifiedName~ArchitectureTests"`. Expected: FAIL (`UnavailableIdentityVerifier` is still there).
- [ ] **Step 3: Add the package, the targets import and `SteamworksGameServerApi`.**
  - Base the code on Task 1's working calls.
  - **Callbacks:** register them with `Callback<T>.CreateGameServer` for `ValidateAuthTicketResponse_t`, `SteamServersConnected_t`, `SteamServersDisconnected_t` and `SteamServerConnectFailure_t`.
  - **Pump:** `RunCallbacks` calls `GameServer.RunCallbacks()`.
  - **Mapping:** map Steam's enums to `SteamBeginAuthResult` and `SteamAuthResponse`, sending anything unknown to `Other`.
  - **Dispose:** `SteamGameServer.LogOff()`, then `GameServer.Shutdown()`.
  - **Logging:** log "Steam game server logged on" or "logged off" on each `LogOnChanged`.
  - **Retrying the logon:** on `SteamServerConnectFailure_t` with `m_bStillRetrying` false, call `LogOnAnonymous()` again after 30 s. The spec keeps the server running and retrying while Steam can't be reached.
- [ ] **Step 4: Wire it into `Program.cs`.**
  - Before building the host, call `SteamworksGameServerApi.TryStart(SteamIdentityVerifier.SpacewarAppId, (ushort)options.Port, version, ...)`.
  - **If it fails:** write `Steam could not start: {error}` to stderr and `return 1`.
  - **Otherwise:** create the verifier with a logger from `LoggerFactory.Create(b => b.AddConsole())`, `Start()` it, and pass it to `RankedServerHost.Build`. Dispose the verifier, then the api, after `RunAsync` returns.
  - Delete `UnavailableIdentityVerifier`.
- [ ] **Step 5: Restore and run the tests.** Run `dotnet restore PrecisionArena.sln`, then `pwsh tools/test.ps1`. Expected: exit 0. In WSL or CI, `dotnet test tests/Server.Tests` also passes (no native file is loaded by any test).
- [ ] **Step 6: Commit,** in two commits:

```bash
git add tools/steamworks server/PrecisionArena.Server tests/Server.Tests "**/packages.lock.json"
git commit -m "feat: sign ranked players in through the steam game server"
git add docs/toolchain-manifest.md docs/decisions/0003-ranked-server-dotnet-round-channel.md
git commit -m "docs: record the pinned steamworks package and native files"
```

---

### Task 5: The dev certificate script

**Files:**
- Create: `tools/dev_certificate.ps1`

**Interfaces:**
- Produces:
  - `artifacts/dev-certificate/ranked-dev.pfx`: no password, ECDSA P-256, self-signed, `CN=PrecisionArena dev`, valid from yesterday for 365 days.
  - `artifacts/dev-certificate/pin.txt`: the pin exactly as `CertificatePin.Compute` makes it (lowercase hex SHA-256 of the SubjectPublicKeyInfo), with no trailing newline.
  - Task 9 reads `pin.txt`.

- [ ] **Step 1: Write the script.**
  - Make the certificate with `[System.Security.Cryptography.ECDsa]::Create([System.Security.Cryptography.ECCurve+NamedCurves]::nistP256)` and `CertificateRequest.CreateSelfSigned`.
  - Export it with `Export([X509ContentType]::Pfx)`.
  - **Pin:** `[Convert]::ToHexStringLower([System.Security.Cryptography.SHA256]::HashData($cert.PublicKey.ExportSubjectPublicKeyInfo()))`.
  - Running it again overwrites both files.
  - Finally print `Set the server's certificate with: $env:Ranked__CertificatePath = '<full path>'`.
- [ ] **Step 2: Run it and check its output.** Run `pwsh tools/dev_certificate.ps1`, then check:

```powershell
$c = [System.Security.Cryptography.X509Certificates.X509CertificateLoader]::LoadPkcs12FromFile('artifacts/dev-certificate/ranked-dev.pfx', $null)
$c.GetECDsaPublicKey().KeySize -eq 256                       # True
($c.NotAfter - [datetime]::Now).TotalDays -gt 360            # True
(Get-Content artifacts/dev-certificate/pin.txt -Raw) -eq [Convert]::ToHexStringLower([System.Security.Cryptography.SHA256]::HashData($c.PublicKey.ExportSubjectPublicKeyInfo()))  # True
git status --porcelain artifacts                             # empty (git-ignored)
```

- [ ] **Step 3: Commit.**

```bash
git add tools/dev_certificate.ps1
git commit -m "build: add the ranked dev certificate script"
```

---

### Task 6: An asynchronous Steam ticket

**Files:**
- Modify: `shared/ClientCore/Ranked/ISteamIdentity.cs`
- Modify: `shared/ClientCore/Ranked/RankedConnection.cs` (`SignInAsync`)
- Modify: `tests/ClientCore.Tests/RankedConnectionTests.cs` (`StubIdentity`, `ThrowingTicketIdentity`)
- Modify: `tests/Ranked.TestSupport/FakeSteamIdentity.cs`

**Interfaces:**
- Produces:

```csharp
public interface ISteamIdentity
{
    ulong SteamId { get; }
    /// <summary>A session ticket for the ranked server, once Steam says it's ready. Names no recipient.</summary>
    Task<byte[]> GetTicketAsync(CancellationToken cancellationToken);
    void CancelTicket();
}
```

- [ ] **Step 1: Write the failing tests** in `RankedConnectionTests.cs`:

```csharp
[Fact] public async Task SignIn_waits_for_the_ticket_before_connecting()
// a PendingTicketIdentity whose GetTicketAsync returns a TaskCompletionSource's task;
// start SignInAsync; await Task.Delay(50);
Assert.Empty(transport.Sent);
// complete the TCS with { 0x0a, 0x0b }; await transport.NextSentAsync() is a HelloMessage with Ticket "0a0b"

[Fact] public async Task SignIn_cancelled_while_waiting_for_the_ticket_never_connects()
// cancel the token before the TCS completes:
await Assert.ThrowsAnyAsync<OperationCanceledException>(() => signIn);
Assert.Empty(transport.Sent); Assert.True(transport.Disposed);
```

- [ ] **Step 2: Run them to make sure they fail.** Run `dotnet test tests/ClientCore.Tests --filter "FullyQualifiedName~RankedConnectionTests"`. Expected: compile errors.
- [ ] **Step 3: Change the interface, `SignInAsync` and the fakes.**
  - `SignInAsync` awaits `identity.GetTicketAsync(cancellationToken)` where it called `GetTicket()`.
  - A cancellation disposes the transport and rethrows.
  - Any other failure keeps today's `RankedSignInException(ConnectionFailed, "Could not get a Steam ticket: ...")`.
  - The fakes return `Task.FromResult(...)` or `Task.FromException<byte[]>(...)`.
- [ ] **Step 4: Run the tests.** Run `dotnet test tests/ClientCore.Tests` and `dotnet test tests/Ranked.IntegrationTests`. Expected: all pass.
- [ ] **Step 5: Commit.**

```bash
git add shared/ClientCore tests/ClientCore.Tests tests/Ranked.TestSupport
git commit -m "feat: wait for steam's ticket before signing in to ranked"
```

---

### Task 7: `ClientCore.Steam`, the game-side Steam identity

**Files:**
- Create: `shared/ClientCore.Steam/PrecisionArena.ClientCore.Steam.csproj`
  - `net10.0`, `RestorePackagesWithLockFile`
  - references `ClientCore`
  - `<PackageReference Include="Steamworks.NET.AnyCPU" Version="[2026.165.3]" ExcludeAssets="native" />`
  - `<InternalsVisibleTo Include="PrecisionArena.ClientCore.Steam.Tests" />`
- Create: `shared/ClientCore.Steam/ISteamClientApi.cs` (internal seam)
- Create: `shared/ClientCore.Steam/SteamworksClientApi.cs` (`[ExcludeFromCodeCoverage]`, the real calls from Task 1)
- Create: `shared/ClientCore.Steam/SteamworksIdentity.cs`
- Create: `shared/ClientCore.Steam/SteamStartException.cs`
- Create: `tests/ClientCore.Steam.Tests/PrecisionArena.ClientCore.Steam.Tests.csproj` (copy `tests/Server.Tests`' package set and pins)
- Create: `tests/ClientCore.Steam.Tests/SteamworksIdentityTests.cs`
- Create: `tests/ClientCore.Steam.Tests/ArchitectureTests.cs`
- Modify: `tests/ClientCore.Tests/ArchitectureTests.cs`
- Modify: `PrecisionArena.sln` (`dotnet sln add` both projects)
- Modify: `tools/test.ps1` (add `@{ Name = 'ClientCoreSteam'; Project = 'tests/ClientCore.Steam.Tests/PrecisionArena.ClientCore.Steam.Tests.csproj'; Include = '[PrecisionArena.ClientCore.Steam]*' }` to `$targets`)
- Modify: `.github/workflows/ci.yml` (add `tests/ClientCore.Steam.Tests` to the `test-linux` loop)

**Interfaces:**
- Consumes: `ISteamIdentity` (Task 6).
- Produces:

```csharp
namespace PrecisionArena.ClientCore.Steam;

public enum SteamStartFailure { SteamNotRunning, NativeLibraryMissing, VersionMismatch, Other }

public sealed class SteamStartException(SteamStartFailure failure, string message) : Exception(message)
{
    public SteamStartFailure Failure { get; } = failure;
}

internal enum SteamInitResult { Ok, NoSteamClient, VersionMismatch, Failed, NativeLibraryMissing }

internal interface ISteamClientApi
{
    SteamInitResult Init(out string detail);
    ulong SteamId { get; }
    /// <summary>Requests a ticket naming no recipient; returns its handle and fills the ticket.</summary>
    uint RequestTicket(byte[] buffer, out int length);
    void CancelTicket(uint handle);
    void RunCallbacks();
    event Action<uint, bool>? TicketReady;   // handle, ok
    void Shutdown();
}

public sealed class SteamworksIdentity : ISteamIdentity, IDisposable
{
    public const int PumpIntervalMs = 10;
    public const int TicketTimeoutMs = 10_000;
    public const int MaxTicketBytes = 1024;
    /// <summary>Starts Steam for App ID 480 and a pump thread. Throws <see cref="SteamStartException"/>.</summary>
    public static SteamworksIdentity Start();
    internal SteamworksIdentity(ISteamClientApi api, bool startPump, TimeSpan ticketTimeout);   // throws SteamStartException on a failed Init; Start() passes TicketTimeoutMs
    internal void Pump();
    // ISteamIdentity members; CancelTicket cancels the last ticket requested; Dispose stops the pump and shuts Steam down once.
}
```

**Messages** (fixed copy, used by the dev client now and the game in plan 4):

| Failure | Message |
|---|---|
| `SteamNotRunning` | `Steam isn't running. Start Steam and sign in, then try again.` |
| `NativeLibraryMissing` | `Steam's library (steam_api64.dll) is missing next to the program.` |
| `VersionMismatch` | `This Steam client is too old for the game. Update Steam and try again.` |
| `Other` | `Steam could not start: {detail}` |

- [ ] **Step 1: Write the failing tests** with a fake `ISteamClientApi` and `startPump: false`:

```csharp
Each_failed_init_becomes_its_start_failure
    // [Theory] NoSteamClient→SteamNotRunning, NativeLibraryMissing→NativeLibraryMissing, VersionMismatch→VersionMismatch, Failed→Other;
    // Assert.Equal(expected, Assert.Throws<SteamStartException>(() => new SteamworksIdentity(fake, false)).Failure)
The_ticket_completes_when_steam_says_it_is_ready
    // GetTicketAsync; Pump with TicketReady(handle, true) queued → bytes equal the fake's ticket
A_ticket_steam_refuses_fails
    // TicketReady(handle, false) → Assert.ThrowsAsync<InvalidOperationException> ("Steam refused the ticket")
A_ticket_steam_never_answers_times_out
    // ticketTimeout 50 ms, no TicketReady → Assert.ThrowsAsync<TimeoutException>; the ticket's handle is cancelled
Cancel_ticket_cancels_the_last_ticket_requested            // fake.Cancelled == [handle]
Dispose_shuts_steam_down_once                              // dispose twice → fake.Shutdowns == 1
```

Plus, in `tests/ClientCore.Steam.Tests/ArchitectureTests.cs` and `tests/ClientCore.Tests/ArchitectureTests.cs`:

```csharp
Only_ClientCore_Steam_references_steamworks
    // ClientCore, Protocol and Simulation assemblies reference nothing starting "Steamworks"
The_game_does_not_reference_the_steam_project_yet
    // client/PrecisionArena.Client.csproj does not contain "ClientCore.Steam"
```

- [ ] **Step 2: Run them to make sure they fail.** Run `dotnet test tests/ClientCore.Steam.Tests`. Expected: compile errors.
- [ ] **Step 3: Implement the identity.**
  - **Starting Steam:** `SteamworksClientApi.Init` maps `SteamAPI.InitEx`'s result and catches `DllNotFoundException` as `NativeLibraryMissing`. It never calls `SteamAPI.RestartAppIfNecessary`.
  - **Tickets:** the identity keeps one `TaskCompletionSource<byte[]>` per handle, completed by `TicketReady`.
  - **Pump thread:** named `steam-callbacks`, background, calling `Pump()` every `PumpIntervalMs`.
- [ ] **Step 4: Run the tests and the gates.** Run `dotnet restore PrecisionArena.sln`, then `pwsh tools/test.ps1`. Expected: exit 0, with ClientCoreSteam line coverage ≥ 80% (`SteamworksClientApi` is excluded).
- [ ] **Step 5: Commit.**

```bash
git add shared/ClientCore.Steam tests/ClientCore.Steam.Tests tests/ClientCore.Tests PrecisionArena.sln tools/test.ps1 .github/workflows/ci.yml
git commit -m "feat: add the game-side steam identity in its own project"
```

---

### Task 8: The bot moves to a library and takes an identity

**Files:**
- Create: `tools/RankedBot/PrecisionArena.RankedBot.csproj`
  - library, `net10.0`, no packages of its own, so no lock file
  - references `shared/ClientCore`, `shared/ClientCore.Channel`, `shared/Protocol` and `server/PrecisionArena.Ranked` (for `RankedTransports`)
- Move: `tests/Ranked.TestSupport/RankedBot.cs` and `tests/Ranked.TestSupport/StopwatchClock.cs` → `tools/RankedBot/` (namespace `PrecisionArena.RankedBot`)
- Modify: `tests/Ranked.TestSupport/PrecisionArena.Ranked.TestSupport.csproj` (reference `tools/RankedBot`)
- Modify: the users of `RankedBot` or `StopwatchClock`: `tests/Ranked.TestSupport/RawChannelClient.cs`, `tests/Ranked.IntegrationTests/{ChannelListenerTests,ChannelTransportTests,FullRoundTests}.cs`, `tests/Ranked.NetworkGate/{HandshakeRun,Program}.cs`
- Modify: `PrecisionArena.sln`

**Interfaces:**
- Produces: `public sealed class RankedBot(RankedServerEndpoint endpoint, ISteamIdentity identity, BotOptions options)`. It signs in with `identity`, and its thread is named `ranked-bot-{identity.SteamId}`. `BotOptions`, `BotRoundReport` and `StopwatchClock` keep their shapes in namespace `PrecisionArena.RankedBot`. The callers pass `new FakeSteamIdentity(steamId)`.

`tools/RankedBot` stays outside the coverage rule, like the test support it came from: it's test code moved so the dev client can reuse it, and the integration tests exercise it.

- [ ] **Step 1: Move the files** with `git mv`, change the namespace and constructor, and update the callers and the solution.
- [ ] **Step 2: Run the ranked tests and the gate build.** Run `pwsh tools/test.ps1` (it builds `Ranked.NetworkGate` too). Expected: exit 0, and `Two_bots_play_full_ranked_rounds_at_once_and_get_official_results` passes.
- [ ] **Step 3: Commit.**

```bash
git add -A tools/RankedBot tests PrecisionArena.sln
git commit -m "refactor: move the ranked bot to a library that takes a steam identity"
```

---

### Task 9: The dev command-line client and the first manual checks

**Files:**
- Create: `tools/RankedDevClient/PrecisionArena.RankedDevClient.csproj`
  - `Exe`, `net10.0`
  - references `ClientCore.Steam` and `tools/RankedBot`
  - imports `tools/steamworks/Steamworks.Natives.targets`
  - copies `steam_appid.txt` to the output
- Create: `tools/RankedDevClient/Program.cs`
- Create: `tools/RankedDevClient/steam_appid.txt` (exactly `480`)
- Create: `docs/phase_2_test_checklist.md` (rows S1–S8 from the spec, with Result columns left blank)
- Modify: `PrecisionArena.sln`

**Interfaces:**
- Consumes: `SteamworksIdentity.Start()` and `SteamStartException` (Task 7), `RankedBot` (Task 8), `pin.txt` (Task 5).
- **Command line:** `dotnet run --project tools/RankedDevClient -- [--host 127.0.0.1] [--port 7443] [--pin <hex>] [--rounds 1] [--wss-only]`
  - With no `--pin`, it reads `artifacts/dev-certificate/pin.txt`, found by walking up from the executable to the folder holding `PrecisionArena.sln`.
  - **Output**, one line per step:
    - `Steam: signed in as {steamId}`
    - `Round {n}: {transport}, score {score}, hits {hits}, misses {misses}`
    - `Error: {code}: {message}`
  - **Exit codes:** 0 ok; 1 bad arguments or no pin; 2 Steam failed to start (print the `SteamStartException` message); 3 sign-in or a round failed (`RankedSignInException`'s code, or the bot's failure).
  - Sign-in failures name the server's error code (`authFailed`, `busy` and so on), and a pin mismatch prints `Error: pin: the server's key does not match the pin`.

- [ ] **Step 1: Write the client**, then build it with `dotnet build tools/RankedDevClient`. Expected: 0 warnings, and `steam_appid.txt` plus `steam_api64.dll` (when `PRECISION_ARENA_STEAMWORKS` is set) in the output.
- [ ] **Step 2: Manual row S1.**
  - If the shell lacks `PRECISION_ARENA_STEAMWORKS`, read it from the user environment (`[Environment]::GetEnvironmentVariable('PRECISION_ARENA_STEAMWORKS','User')`), as with `PRECISION_ARENA_GODOT`.
  - Windows may ask the owner to allow the server through the firewall on first start. Local runs need no inbound rule.
  - Run `pwsh tools/dev_certificate.ps1`.
  - Start the server in one console: set `$env:Ranked__CertificatePath` as printed, then `dotnet run --project server/PrecisionArena.Server`, and wait for "Steam game server logged on".
  - Run the dev client in another console.
  - Expected: `Steam: signed in as <the owner's id>`, then `Round 1: channel, ...`, exit 0. Record the output in the checklist.
- [ ] **Step 3: Manual row S7.** Run the dev client with `--pin 00`. Expected: exit 3 with the pin message, and no sign-in logged by the server.
- [ ] **Step 4: Manual rows S2 and S3, done by the owner.**
  - **S2:** quit Steam and run the dev client. Expected: exit 2, "Steam isn't running…".
  - **S3:** block the server process's outbound traffic with a Windows Firewall rule (admin), restart the server and run the dev client. Expected: `Error: authFailed: the login service is unavailable` (or "did not answer in time").
  - Ask the owner to run them, then record the results.
- [ ] **Step 5: Commit.**

```bash
git add tools/RankedDevClient docs/phase_2_test_checklist.md PrecisionArena.sln
git commit -m "feat: add a dev client that plays ranked rounds with real steam"
```

---

### Task 10: Connection caps, one login per player, and the block list

**Files:**
- Create: `server/PrecisionArena.Server/Connections/ConnectionRegistry.cs`
- Create: `server/PrecisionArena.Server/Identity/IBlockList.cs` (`IBlockList` and `EmptyBlockList`)
- Modify: `server/PrecisionArena.Server/RankedServerOptions.cs` (`MaxConnections = 64`, `MaxConnectionsPerAddress = 4`)
- Modify: `server/PrecisionArena.Server/appsettings.json` (the same two)
- Modify: `server/PrecisionArena.Server/RankedServerHost.cs`
  - `Build` gains `IBlockList? blockList = null` (default `EmptyBlockList.Instance`)
  - registers the registry
  - `AcceptAsync` refuses over a cap
- Modify: `server/PrecisionArena.Server/Connections/PlayerConnection.cs` (constructor takes the registry and block list; blocked check, then `SignIn`, after acceptance; `SignOut` on close)
- Modify: `tests/Ranked.TestSupport/TestServer.cs` (`StartAsync(..., IBlockList? blockList = null)`)
- Test: `tests/Server.Tests/ConnectionRegistryTests.cs`, `tests/Ranked.IntegrationTests/LimitsTests.cs`

**Interfaces:**
- Produces:

```csharp
public interface IBlockList { bool IsBlocked(ulong steamId); }
public sealed class EmptyBlockList : IBlockList { public static EmptyBlockList Instance { get; } = new(); public bool IsBlocked(ulong steamId) => false; }

public sealed class ConnectionRegistry<TConnection> where TConnection : class
{
    public ConnectionRegistry(int maxConnections, int maxConnectionsPerAddress, int maxRounds);
    /// <summary>Counts the connection in; refusal is RankedErrorCodes.Busy over a cap, ServerShutdown while draining. IPv4-mapped addresses count as IPv4.</summary>
    public bool TryAdmit(IPAddress address, [NotNullWhen(true)] out IDisposable? admission, [NotNullWhen(false)] out string? refusal);
    /// <summary>Makes the connection the Steam ID's own and returns the one it displaces, or null.</summary>
    public TConnection? SignIn(ulong steamId, TConnection connection);
    /// <summary>Removes the Steam ID only while this connection is still its own.</summary>
    public void SignOut(ulong steamId, TConnection connection);
    public int OpenConnections { get; }
    // Task 11 adds rounds, Task 12 adds the drain.
}
```

- **Refusing a connection:** `AcceptAsync` accepts the WebSocket, sends `error { code: refusal, message: "the server is full" | "the server is stopping" }`, closes with 1008 (1001 for `serverShutdown`) and returns.
- **The displaced connection** is told `Fail(RankedErrorCodes.Replaced, "signed in elsewhere")` after the new connection's lock is released, never under it.
- **A blocked player** gets `FailLocked(RankedErrorCodes.Blocked, "this player is blocked")`, and its session is disposed.

- [ ] **Step 1: Write the failing unit tests** (`ConnectionRegistryTests`):

```csharp
A_fifth_admission_from_one_address_is_refused_with_busy       // max 64/4: four true, fifth false, refusal "busy"
Admissions_over_the_total_are_refused_with_busy               // (2, 10, 32): third refused
Disposing_an_admission_frees_its_place
An_ipv4_mapped_address_counts_as_its_ipv4_address
Signing_in_twice_returns_the_displaced_connection             // SignIn(id, a) == null; SignIn(id, b) == a
Signing_out_a_displaced_connection_keeps_the_new_one          // SignOut(id, a) then SignIn(id, c) == b
```

- [ ] **Step 2: Write the failing integration tests** (`LimitsTests`):

```csharp
A_fifth_connection_from_one_address_is_refused_with_busy      // 4 RawRankedClients connected (no hello); the 5th receives error busy then close
A_closed_connection_frees_its_place_for_another
A_second_sign_in_replaces_the_first_and_aborts_its_round_as_replaced
    // A signs in as X and starts a round; B signs in as X → A gets error "replaced"; B gets welcome;
    // server.Store.Snapshot().Single().Envelope.End.AbortReason == "replaced"
A_refused_second_sign_in_leaves_the_first_playing
    // B sends hello for X with a wrong ticket → B gets authFailed; A still receives a ping within 1 s and its round runs
A_blocked_player_is_refused_with_blocked_and_its_session_ended
    // TestServer with a block list holding X → error "blocked"; Verifier.Ended contains X
```

- [ ] **Step 3: Run them to make sure they fail.** Run `dotnet test tests/Server.Tests --filter "FullyQualifiedName~ConnectionRegistryTests"` and `dotnet test tests/Ranked.IntegrationTests --filter "FullyQualifiedName~LimitsTests"`. Expected: compile errors.
- [ ] **Step 4: Implement the registry, the block list and the wiring** as specified above.
- [ ] **Step 5: Run the tests.** Run `pwsh tools/test.ps1`. Expected: exit 0.
- [ ] **Step 6: Manual row S4.** With the server and one dev client in a round (`--rounds 3`), start a second dev client on the same account. Expected: the first prints `Error: replaced: ...` and the second plays. Record the result. If Task 1 found that Steam allows two sessions without `DuplicateRequest`, note that the supersede path was not exercised.
- [ ] **Step 7: Commit.**

```bash
git add server/PrecisionArena.Server tests/Server.Tests tests/Ranked.TestSupport tests/Ranked.IntegrationTests docs/phase_2_test_checklist.md
git commit -m "feat: cap ranked connections and keep one login per player"
```

---

### Task 11: The round cap, message and shot rates, and the per-round shot cap

**Files:**
- Create: `server/PrecisionArena.Server/Connections/MessageRateLimiter.cs`
- Modify: `server/PrecisionArena.Server/Connections/ConnectionRegistry.cs` (add `TryStartRound`, `EndRound`, `RunningRounds`)
- Modify: `server/PrecisionArena.Server/RankedServerOptions.cs` and `appsettings.json` (`MaxRounds = 32`, `MaxMessagesPerSecond = 40`, `MaxShotsPerSecond = 20`, `MaxShotsPerRound = 1500`)
- Modify: `server/PrecisionArena.Server/Connections/PlayerConnection.cs`
- Test: `tests/Server.Tests/MessageRateLimiterTests.cs`, `tests/Server.Tests/ConnectionRegistryTests.cs`, `tests/Ranked.IntegrationTests/LimitsTests.cs`

**Interfaces:**
- Produces:

```csharp
public sealed class MessageRateLimiter
{
    public MessageRateLimiter(int maxMessagesPerSecond, int maxShotsPerSecond);
    /// <summary>
    /// False when this message would make more than the limits within the last second (now − 1 s, now]. An arrival
    /// earlier than the latest seen counts as the latest. A refused message isn't counted.
    /// </summary>
    public bool TryCount(long arrivalUs, bool isShot);
}
// ConnectionRegistry<T>: public bool TryStartRound(); public void EndRound(); public int RunningRounds { get; }
```

- **The rate check:** in `OnReadyMessageLocked`, every message is counted first (`isShot: message is ShotMessage`). A refusal is `FailLocked(RankedErrorCodes.RateLimited, "more than {n} messages a second")` (or "shots a second").
- **The per-round shot cap:** a counter that resets with each round. Shot 1,501 is `FailLocked(RankedErrorCodes.RateLimited, "more than 1500 shots in one round")`.
- **The round cap:** `OnStartRoundLocked` calls `TryStartRound()` first. On `false` it posts a non-closing `error { busy, "the server is full" }`.
- **Releasing a round:** `EndRound()` runs exactly where `_round` is set back to null: in `AfterRoundCallLocked` and in the `AbortRoundLocked` catch.

- [ ] **Step 1: Write the failing unit tests:**

```csharp
Forty_messages_in_one_instant_pass_and_the_41st_fails      // 40 × TryCount(0,false) true; 41st false
Twenty_shots_pass_and_the_21st_fails_within_a_second       // shots at 0..19 ms true; at 999_999 µs false
The_window_slides_after_one_second                         // 40 at 0; TryCount(1_000_000,false) true; TryCount(999_999,…) was false
A_refused_message_is_not_counted                           // after a refusal at t, 40 at t+1 s pass… then 41st fails
An_arrival_earlier_than_the_last_counts_as_the_last        // 40 at 1_000_000; TryCount(10, false) false (treated as 1_000_000)
Rounds_over_the_cap_are_refused_and_ending_one_frees_a_slot   // registry (64,4,2): true,true,false; EndRound; true
```

- [ ] **Step 2: Write the failing integration tests:**

```csharp
A_start_over_the_round_cap_gets_busy_and_the_connection_stays    // MaxRounds=1: B gets error busy, then a ping; after A stops, B's start gets roundStarting
A_message_flood_closes_with_rateLimited                          // 41 stopRound naming another round, sent back to back
A_shot_flood_closes_with_rateLimited_and_aborts_the_round_as_protocolViolation   // 21 shots in a running round; stored AbortReason "protocolViolation"
The_shot_after_the_per_round_cap_closes_with_rateLimited         // MaxShotsPerRound=3: 4th shot
```

- [ ] **Step 3: Run them to make sure they fail.** Run the two filters as in Task 10. Expected: compile errors or failures.
- [ ] **Step 4: Implement the limiter and the wiring** as specified above.
- [ ] **Step 5: Run the tests.** Run `pwsh tools/test.ps1`. Expected: exit 0, and `Two_bots_play_full_ranked_rounds_at_once_and_get_official_results` still passes with every limit on.
- [ ] **Step 6: Commit.**

```bash
git add server/PrecisionArena.Server tests/Server.Tests tests/Ranked.IntegrationTests
git commit -m "feat: limit ranked rounds, message rates and shots per round"
```

---

### Task 12: The graceful 70 s shutdown

**Files:**
- Create: `server/PrecisionArena.Server/ShutdownDrain.cs`
- Modify: `server/PrecisionArena.Server/Connections/ConnectionRegistry.cs` (the drain members below)
- Modify: `server/PrecisionArena.Server/RankedServerOptions.cs` and `appsettings.json` (`ShutdownDrainMs = 70000`)
- Modify: `server/PrecisionArena.Server/RankedServerHost.cs`
  - register `ShutdownDrain`
  - set `HostOptions.ShutdownTimeout` to `ShutdownDrainMs + 15 s`
  - remove `ApplicationStopping.Register(listener.Dispose)`
- Modify: `server/PrecisionArena.Server/Connections/PlayerConnection.cs` (`RunAsync(CancellationToken aborted)`, which reads the drain tokens from the registry)
- Modify: `tests/Ranked.TestSupport/TestServer.cs`
  - `ShutdownDrainMs = 0` unless the test configures it
  - add `public Task StopAsync()`, so a test can stop the server while it keeps using clients
- Test: `tests/Server.Tests/ConnectionRegistryTests.cs`, `tests/Ranked.IntegrationTests/ShutdownTests.cs`

**Interfaces:**
- Produces:

```csharp
// ConnectionRegistry<T>:
public CancellationToken DrainStarted { get; }   // cancelled by BeginDrain
public CancellationToken DrainEnded { get; }     // cancelled by EndDrain
public void BeginDrain();                        // TryAdmit then refuses with ServerShutdown, TryStartRound returns false
public void EndDrain();
public Task WhenNoRoundsAsync(CancellationToken cancellationToken);

internal sealed class ShutdownDrain : IHostedLifecycleService
// StoppingAsync:
//   BeginDrain;
//   await WhenNoRoundsAsync, bounded by ShutdownDrainMs;
//   EndDrain;
//   dispose the ChannelListener if there is one.
// The other members are no-ops.
```

- **When `DrainStarted` fires:** a connection with no round runs `FailLocked(ServerShutdown, "the server is stopping")` at once. A connection with a round marks itself draining. When that round ends, after its events are posted, it fails with `ServerShutdown`. A `startRound` during the drain gets `FailLocked(ServerShutdown, ...)`.
- **When `DrainEnded` fires:** `Fail(ServerShutdown, ...)`. That aborts any round still running as `ServerShutdown`, through `CloseReason`.

- [ ] **Step 1: Write the failing tests:**

```csharp
// ConnectionRegistryTests
Draining_refuses_admissions_with_serverShutdown_and_new_rounds
When_no_rounds_completes_once_the_last_round_ends

// ShutdownTests (configure ShutdownDrainMs as noted)
An_idle_connection_is_closed_with_serverShutdown_as_the_drain_starts              // 5000 ms: error within 1 s
A_round_running_at_stop_plays_on_and_its_connection_closes_once_it_ends
    // 5000 ms: start round; StopAsync in the background; after 300 ms a shot still gets shotDecided;
    // stopRound(restart) → roundEnded aborted "restart", then error serverShutdown; stored AbortReason "restart"
A_round_still_running_when_the_drain_ends_is_aborted_as_serverShutdown           // 300 ms; stored AbortReason "serverShutdown"
A_connection_during_the_drain_is_refused_with_serverShutdown
A_round_on_the_channel_plays_on_during_the_drain
    // 5000 ms: RankedConnection over ChannelRankedTransport, bound; start round; StopAsync in the background;
    // after 1 s a shot still gets shotDecided on the channel
```

Also update `RoundWiringTests.Stopping_the_server_aborts_rounds_with_serverShutdown`. It keeps passing because `TestServer` defaults the drain to 0. Check that it does.

- [ ] **Step 2: Run them to make sure they fail.** Run `dotnet test tests/Ranked.IntegrationTests --filter "FullyQualifiedName~ShutdownTests"`. Expected: failures (today every connection closes at once).
- [ ] **Step 3: Implement the drain** as specified above.
- [ ] **Step 4: Run the tests.** Run `pwsh tools/test.ps1`. Expected: exit 0, and no test run is slower by more than a few seconds (the test drain is 0 by default).
- [ ] **Step 5: Commit.**

```bash
git add server/PrecisionArena.Server tests/Server.Tests tests/Ranked.TestSupport tests/Ranked.IntegrationTests
git commit -m "feat: let ranked rounds finish for up to 70 s on shutdown"
```

---

### Task 13: The stats log and log hygiene

**Files:**
- Create: `server/PrecisionArena.Server/Stats/ServerStats.cs`
- Create: `server/PrecisionArena.Server/Stats/ServerStatsLog.cs` (`BackgroundService`)
- Modify: `server/PrecisionArena.Server/RankedServerOptions.cs` and `appsettings.json` (`StatsIntervalMs = 60000`)
- Modify: `server/PrecisionArena.Server/RankedServerHost.cs` (register both; `Build` gains `Action<ILoggingBuilder>? logging = null`, applied to the builder's logging)
- Modify: `server/PrecisionArena.Server/Connections/PlayerConnection.cs` (count events)
- Modify: `tests/Ranked.TestSupport/TestServer.cs` (`StartAsync(..., ILoggerProvider? logs = null)`)
- Create: `tests/Ranked.TestSupport/CapturingLoggerProvider.cs` (keeps every formatted message and its exception text)
- Test: `tests/Server.Tests/ServerStatsTests.cs`, `tests/Ranked.IntegrationTests/LogHygieneTests.cs`

**Interfaces:**
- Produces:

```csharp
public sealed class ServerStats
{
    public const int MaxRttSamples = 10_000;
    public void SignInFailed();
    public void RoundStarted();
    public void RoundEnded(bool completed);
    public void LateRejection();              // a shot decided Rejected with reason RankedRejectReasons.Late
    public void Rtt(long rttUs);              // dropped past MaxRttSamples in one interval
    /// <summary>The counts since the last snapshot, then resets them.</summary>
    public ServerStatsSnapshot TakeSnapshot(int connections);
}

public sealed record ServerStatsSnapshot(
    int Connections, int SignInFailures, int RoundsStarted, int RoundsCompleted, int RoundsAborted, int LateRejections,
    double? RttP50Ms, double? RttP95Ms);   // nearest-rank percentiles; null with no samples
```

- **The log line:** `ServerStatsLog` logs every `StatsIntervalMs` at Information:

  `Stats: {Connections} connections, {SignInFailures} sign-in failures, {RoundsStarted} rounds started, {RoundsCompleted} completed, {RoundsAborted} aborted, {LateRejections} late rejections, RTT p50 {RttP50Ms} ms, p95 {RttP95Ms} ms`

- [ ] **Step 1: Write the failing tests:**

```csharp
// ServerStatsTests
A_snapshot_counts_since_the_last_and_resets
Rtt_percentiles_use_nearest_rank                 // samples 1..100 ms → p50 50, p95 95
Rtt_samples_past_the_cap_are_dropped             // 10_001 samples of which the last is 1e9 µs → p95 unaffected
A_snapshot_with_no_samples_has_no_percentiles

// LogHygieneTests (StatsIntervalMs = 200, a CapturingLoggerProvider)
No_log_line_holds_a_ticket_or_a_round_key
    // sign in as X, start a round, stop it; wait 500 ms;
    // no captured text contains Convert.ToHexStringLower(FakeIdentityVerifier.TicketFor(X)),
    // nor Encoding.UTF8.GetString(FakeIdentityVerifier.TicketFor(X)), nor the stored record's RoundKey,
    // nor Convert.ToBase64String(server.Certificate.GetECDsaPrivateKey()!.ExportPkcs8PrivateKey())
The_stats_line_is_logged_each_interval          // a captured message starts with "Stats: "
```

- [ ] **Step 2: Run them to make sure they fail.** Run the two filters. Expected: compile errors.
- [ ] **Step 3: Implement the stats and the hooks.**
  - `SignInFailed` where verification fails.
  - `RoundStarted` in `OnStartRoundLocked`.
  - `RoundEnded` where `_round` becomes null.
  - `LateRejection` while posting round events.
  - `Rtt` on each pong sample.
- [ ] **Step 4: Run the tests.** Run `pwsh tools/test.ps1`. Expected: exit 0.
- [ ] **Step 5: Commit.**

```bash
git add server/PrecisionArena.Server tests/Server.Tests tests/Ranked.TestSupport tests/Ranked.IntegrationTests
git commit -m "feat: log ranked server stats once a minute without secrets"
```

---

### Task 14: The parked server fixes from plan 1

**Files:**
- Modify: `server/PrecisionArena.Server/PrecisionArena.Server.csproj` (`<InternalsVisibleTo Include="PrecisionArena.Server.Tests" />`)
- Modify: `server/PrecisionArena.Server/Connections/Outbox.cs`
- Modify: `server/PrecisionArena.Server/Connections/PlayerConnection.cs` (ping pruning, the RTT clamp)
- Modify: `shared/Protocol/Ranked/RankedPayloadLimits.cs` (`public const int MaxRttMs = 60_000;` and use it in the validator)
- Modify: `server/PrecisionArena.Server/Scheduling/WindowsTimerResolution.cs` (add `TryIgnoreThrottling()`)
- Modify: `server/PrecisionArena.Server/Scheduling/RoundScheduler.cs` (call it in `Run`, and log a warning when it fails on Windows)
- Test: `tests/Server.Tests/OutboxTests.cs`, `tests/Server.Tests/SchedulerTests.cs`, `tests/Server.Tests/PlayerConnectionOverflowTests.cs`, `tests/Ranked.IntegrationTests/HandshakeTests.cs`

**Interfaces:**
- **`Outbox.TryPost`** returns false without writing once `Overflowed` is true.
- **`PlayerConnection`:**
  - `private const long PingStaleUs = 10_000_000;` Each ready tick removes pings in flight older than that.
  - The posted `RttMs` is `Math.Min(_rtt.EstimateUs / 1000, RankedPayloadLimits.MaxRttMs)`.
- **`WindowsTimerResolution.TryIgnoreThrottling()`:** `SetProcessInformation(GetCurrentProcess(), ProcessPowerThrottling, &state, sizeof)` with `Version = 1`, `ControlMask = 0x4` (`PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION`) and `StateMask = 0`. It returns true on success, and false off Windows.

- [ ] **Step 1: Write the failing tests:**

```csharp
// OutboxTests
After_an_overflow_nothing_more_is_posted
    // capacity 1: TryPost(a) true, TryPost(b) false (overflowed); read a; TryPost(c) false; reader then has nothing

// SchedulerTests
On_windows_the_process_opts_out_of_timer_throttling     // if (!OperatingSystem.IsWindows()) return; Assert.True(WindowsTimerResolution.TryIgnoreThrottling())

// PlayerConnectionOverflowTests
A_client_that_never_reads_is_closed_when_its_outbox_overflows
    // a fake WebSocket: ReceiveAsync yields one hello frame then waits; SendAsync never completes; Abort records a call.
    // OutboxCapacity = 2, ChannelEnabled = false, a test IIdentityVerifier that accepts.
    // RunAsync completes within 5 s, and the fake saw Abort.

// HandshakeTests
Pings_left_unanswered_for_ten_seconds_are_forgotten
    // AutoPong answers only every other ping for 11 s; then a pong for the first unanswered ping id
    // gets error protocolViolation (it was pruned)
```

- [ ] **Step 2: Run them to make sure they fail.** Run `dotnet test tests/Server.Tests` and the HandshakeTests filter. Expected: failures or compile errors.
- [ ] **Step 3: Implement the four fixes** as specified above.
- [ ] **Step 4: Run the tests.** Run `pwsh tools/test.ps1`. Expected: exit 0.
- [ ] **Step 5: Commit,** in two commits:

```bash
git add server/PrecisionArena.Server/Connections/Outbox.cs server/PrecisionArena.Server/Connections/PlayerConnection.cs shared/Protocol tests/Server.Tests/OutboxTests.cs tests/Server.Tests/PlayerConnectionOverflowTests.cs tests/Ranked.IntegrationTests/HandshakeTests.cs server/PrecisionArena.Server/PrecisionArena.Server.csproj
git commit -m "fix: bound the ranked server's pings in flight and its outbox after overflow"
git add server/PrecisionArena.Server/Scheduling tests/Server.Tests/SchedulerTests.cs
git commit -m "fix: keep windows from throttling the ranked server's timer"
```

---

### Task 15: Channel hardening

**Files:**
- Create: `server/PrecisionArena.Server/Channel/UnverifiedDatagramLimiter.cs`
- Create: `server/PrecisionArena.Server/Channel/ReceiveBackoff.cs`
- Modify: `server/PrecisionArena.Server/Channel/ChannelListener.cs`
  - `ChannelListenerOptions` gains `int MaxUnverifiedPerAddressPerSecond = 10`
  - `Dispatch` counts every datagram it would hand to `Verify`
  - `Run` uses `ReceiveBackoff` for non-reset `SocketException`s
- Modify: `server/PrecisionArena.Server/RankedServerOptions.cs` and `appsettings.json` (`ChannelMaxUnverifiedPerAddressPerSecond = 10`, passed to the listener)
- Test: `tests/Server.Tests/UnverifiedDatagramLimiterTests.cs`, `tests/Server.Tests/ReceiveBackoffTests.cs`, `tests/Server.Tests/RankedServerOptionsTests.cs`, `tests/Ranked.IntegrationTests/ChannelListenerTests.cs`

**Interfaces:**
- Produces:

```csharp
public sealed class UnverifiedDatagramLimiter
{
    public const int MaxTrackedAddresses = 1024;
    public UnverifiedDatagramLimiter(int maxPerAddressPerSecond);
    /// <summary>
    /// Fixed one-second windows per address. When the table is full, entries whose window has ended are pruned; if it's
    /// still full, a new address is refused.
    /// </summary>
    public bool TryCount(IPAddress address, long nowUs);
}

public sealed class ReceiveBackoff
{
    /// <summary>Delay before the next receive: 1 ms, doubling to at most 100 ms. <paramref name="log"/> is true for the first failure in a run and every 100th after.</summary>
    public TimeSpan Failed(out bool log);
    public void Succeeded();
}
```

- [ ] **Step 1: Write the failing tests:**

```csharp
// UnverifiedDatagramLimiterTests (limit 10)
Ten_from_one_address_pass_and_the_eleventh_is_dropped
A_new_second_starts_a_new_count              // 10 at 0, then TryCount(addr, 1_000_000) true
Addresses_are_counted_apart
Stale_entries_are_pruned_to_make_room        // fill 1024 addresses at t=0; a new one at t=1_000_000 passes
A_full_table_of_live_entries_refuses_a_new_address

// ReceiveBackoffTests
Delays_double_from_one_to_a_hundred_milliseconds   // 1,2,4,8,16,32,64,100,100 ms
Logging_happens_on_the_first_failure_and_every_hundredth
Success_resets_the_delay_and_the_count

// tests/Server.Tests/RankedServerOptionsTests.cs
RankedServerOptions_defaults_match_the_spec
    // MaxConnections 64, MaxConnectionsPerAddress 4, MaxRounds 32, MaxMessagesPerSecond 40, MaxShotsPerSecond 20,
    // MaxShotsPerRound 1500, ShutdownDrainMs 70000, StatsIntervalMs 60000, ChannelMaxUnverifiedPerAddressPerSecond 10,
    // HelloTimeoutMs 5000, VerifyTimeoutMs 10000
The_shipped_appsettings_bind_to_the_same_limits
    // bind server/PrecisionArena.Server/appsettings.json's "Ranked" section: the same values as the defaults

// ChannelListenerTests (hostile)
Oversized_datagrams_get_no_reply_and_no_state      // a 2,000-byte datagram: nothing back within 300 ms; SessionCount 0
Hello_spam_from_many_ports_of_one_address_is_bounded
    // 50 cookie-less ClientHellos from 50 sockets on 127.0.0.1 within 200 ms: at most 10 HelloVerifyRequests come back
The_session_total_is_capped
    // options MaxSessions 3, MaxSessionsPerAddress 10, MaxUnverifiedPerAddressPerSecond 100: a 4th link never establishes
```

Existing honest-handshake tests, including `The_handshake_survives_a_lost_flight` and `A_fifth_link_from_one_address_is_ignored`, must still pass at the default of 10. If one fails only because four links from one address need more than 10 unverified datagrams in a second, raise that test's own limit and say why in a comment. Don't change the default.

- [ ] **Step 2: Run them to make sure they fail.** Run `dotnet test tests/Server.Tests` and `dotnet test tests/Ranked.IntegrationTests --filter "FullyQualifiedName~ChannelListenerTests"`. Expected: compile errors.
- [ ] **Step 3: Implement the limiter, the backoff and the wiring** as specified above.
- [ ] **Step 4: Run the tests.** Run `pwsh tools/test.ps1`. Expected: exit 0.
- [ ] **Step 5: Commit.**

```bash
git add server/PrecisionArena.Server tests/Server.Tests tests/Ranked.IntegrationTests
git commit -m "feat: limit unverified round channel datagrams per address"
```

---

### Task 16: The gate re-run, Linux, the remaining manual rows and the docs

**Files:**
- Modify: `docs/ranked-network-gate.md` (a "Profile B with plan 2's limits" section)
- Modify: `docs/phase_2_test_checklist.md` (S5, S6, S8 results)
- Modify: `docs/superpowers/specs/2026-11-27-ranked-foundation-design.md`
  - status line: "approved"
  - "Encryption is standard TLS" → "…on WSS"
  - the limits table's rate rows → `rateLimited`
  - its threat table in line with the plan 2 spec's Threats section
- Modify: `docs/superpowers/specs/2026-11-29-ranked-round-channel-design.md` (threat table: the two residuals)
- Modify: `GLOSSARY.md` (add **Block list**)
- Modify: `docs/decisions/0003-ranked-server-dotnet-round-channel.md` (the Steam check's findings that matter for operations: ports, outbound access, withdrawal delay)

- [ ] **Step 1: Re-run the gate on profile B.** Run `pwsh tools/network_gate.ps1` for profile B over the channel, as `docs/ranked-network-gate.md` describes. Expected: PASS within the budget (≥ 99.5% accepted, ≤ 0.5 s lost per round), with no `rateLimited` close. Record the numbers.
- [ ] **Step 2: Manual row S6.**
  - `dotnet publish server/PrecisionArena.Server -r linux-x64 --self-contained -c Release -o artifacts/server-linux`, then copy `libsteam_api.so` beside it.
  - Run it in WSL Ubuntu with the dev certificate, using SteamCMD's `steamclient.so` from Task 1.
  - Run the dev client from Windows against the WSL address.
  - Expected: as S1. Record the result.
- [ ] **Step 3: Manual rows S5 and S8, done by the owner.**
  - **S5:** quit Steam during a dev-client round. Expected: the server logs the withdrawal and stores the round as `SteamInvalid` within the delay Task 1 measured.
  - **S8:** copy item 9's result from `research/steam_check.md`. Task 1 Step 3 ran it on the owner's account, which had never run Spacewar.
- [ ] **Step 4: Update the docs** listed above. The threat rows come verbatim from the plan 2 spec's Threats section. If Task 1 or Task 10 found a replacement residual, add it to "Playing as someone else".
- [ ] **Step 5: Run the gates once more.** Run `pwsh tools/test.ps1`. Expected: exit 0.
- [ ] **Step 6: Commit,** in two commits:

```bash
git add docs/ranked-network-gate.md docs/phase_2_test_checklist.md
git commit -m "docs: record the plan 2 gate re-run and manual checks"
git add docs/superpowers/specs GLOSSARY.md docs/decisions
git commit -m "docs: bring the ranked specs and adr in line with steam login"
```
