# Ranked Chaos in Godot Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Let a signed-in Windows player browse global standings, play fixed Ranked Chaos, and see an official result once the server has saved both score and replay.

**Architecture:** One application-owned coordinator pumps ranked messages across deferred Godot screen changes. Engine-free ClientCore owns attempt identity, board selection, round settlement and safe presentation data. Godot composes the real Steam and channel adapters lazily and reuses the practice arena components without invoking the practice recorder.

**Tech Stack:** Godot 4.7.2 .NET, GL Compatibility, SDK 10.0.403, net10.0, Steamworks.NET.AnyCPU [2026.165.3], BouncyCastle.Cryptography 2.7.0, xUnit and PowerShell 7.

**Spec:** [Phase 2, Plan 4A · Ranked Chaos in the Godot client](../specs/2026-12-21-ranked-godot-design.md) and [interactive preview](../specs/2026-12-21-ranked-godot-mockups/ranked.html). Execute after [Plan 3](2026-12-21-ranked-storage-and-board.md) passes its storage, transport and restart checks.

## Global Constraints

- Keep the 1920×1080 logical arena, 96-unit HUD, 18-unit type floor, Neon theme and local Orbitron / Exo 2. Check 1280×720 and 2560×1440.
- Keep four practice modes, custom rules, offline play, unverified results, history, local bests, diagnostics, replay files and settings working with no endpoint, network or Steam.
- Use v3 on `/ranked/v1`, pinned server key, one connection per attempt and only `chaos_click_v1`. Preserve all simulation, compensation and scoring rules. Never upload samples or diagnostic data.
- Keep platform dependencies in adapters and the app composition layer. No native or network calls in input or frame callbacks. Keep SQL, Steamworks, DTLS and Godot out of ClientCore, Protocol and Simulation.
- Client claims give no proof of protection. Only the matching committed server completion is official. No local result, resubmission or rank inferred from a refresh.
- Use fake Steam and loopback servers in automation. Keep hosted deployment, external testers, distribution, public release and live round acceptance separate.

## Review Focus

1. A cancelled attempt finishes as practice starts. Stay in practice, cancel the ticket and tear down that attempt once (Task 4).
2. A player changes tabs during a slow refresh and names arrive late. Display only the last requested tab's complete data and names (Task 5).
3. A stop precedes roundStarting, then a completion races restart. Send at most one stop and preserve the completion (Tasks 3 and 6).
4. Focus and window size change during finalization before another target appears. Remember the first interruption and never recapture or fire (Task 6).
5. A release is packaged from another working directory. Use the executable's own config and leave the matching practice archive untouched (Tasks 1 and 12).

---

## File map and verification conventions

Expand paths from this table. Braces enumerate files. Each task's **Files** line lists its staging scope. Keep direct Steamworks calls inside the Steam adapter and all fake screen data inside diagnostics.

| Root | Responsibility |
|---|---|
| `C` = `shared/ClientCore/Ranked` | Config, social contracts, session metadata, coordinator, lobby and round state. |
| `S` = `shared/ClientCore.Steam` | Existing Steam identity pump and native API implementation. |
| `A` = `client/app`, `R` = `client/features/ranked` | Adapter creation, deferred routing, lobby, arena and results. |
| `G` = `client/diagnostics` | Extend SmokeTest and add a scripted offline ranked environment. |
| `U` = `tests/ClientCore.Tests`, `V` = `tests/ClientCore.Steam.Tests`, `I` = `tests/Ranked.IntegrationTests` | State, adapter and real protocol regression tests respectively. |
| `tools/`, `research/`, `docs/` | Editor endpoint, export inventory, packaging and owner checklist. |

Run `dotnet restore PrecisionArena.sln --locked-mode` at the repo root. Use this PowerShell helper for focused tests. Red means the specified missing interface or broken assertion. Green requires tests discovered, zero failures. Each assertion excerpt uses the inputs described in that step. For Godot run `pwsh tools/smoke.ps1` with `PRECISION_ARENA_GODOT` set to the 4.7.2 .NET console executable. Require exit 0 and `SMOKE PASS`. For each commit use `git add -- <expanded task paths>`, `git diff --cached --check -- <expanded task paths>` and `git commit -m "<listed message>" -- <expanded task paths>`. Exclude unrelated changes and generated artifacts.

```powershell
function Invoke-GameCheck([string]$project, [string]$filter) {
    dotnet test "tests/$project/PrecisionArena.$project.csproj" --no-restore --filter $filter
    if ($LASTEXITCODE -ne 0) { throw "Test run failed for $project" }
}
```

### Task 1 — Validate the endpoint before acquiring a ticket

**Files** — Create `C/RankedConfig.cs`, `U/RankedConfigTests.cs`. Edit `tools/dev_certificate.ps1`.

**Interfaces** — Use `RankedServerEndpoint(string Host, int Port, string CertificatePin)`. Produce `RankedConfig(RankedServerEndpoint Endpoint, string BuildId)` with static `Read(string executableDirectory, string? editorCertificateDirectory) -> RankedConfig` and `Parse(ReadOnlySpan<byte> utf8) -> RankedConfig`. Use `InvalidDataException` for invalid content. The app supplies absolute directories.

- [ ] Write `Executable_location_beats_working_directory` using isolated paths and a decoy configuration. Assert `Assert.Equal("packaged", RankedConfig.Read(exeDir, null).BuildId); Assert.Equal("dev", RankedConfig.Read(exeDir, editorDir).BuildId);`. Remove the packaged file and assert `Assert.Throws<FileNotFoundException>(() => RankedConfig.Read(exeDir, null));`. Avoid mutating the test process's working directory.
- [ ] Write `Strict_four_field_endpoint`. With valid JSON padded by whitespace to 4096 bytes assert `Assert.Equal(65535, config.Endpoint.Port);`. For 4097 bytes, malformed UTF-8, duplicates, unknown/missing members, empty values, noninteger ports, 0/65536, URLs, credentials, IPv6, numeric shorthand, bad labels, uppercase/short pin, control characters or 65-character ID assert `Assert.Throws<InvalidDataException>(() => RankedConfig.Parse(bytes));`.
- [ ] Run `Invoke-GameCheck ClientCore.Tests RankedConfigTests`. Expect missing parser.
- [ ] Read only `ranked_server.json` from the selected directory with a 4097-byte sentinel. Require exactly host, port, pin and buildId, bare DNS labels or dotted decimal IPv4, integer port 1–65535, 64 lowercase hex pin and 1–64 printable ASCII build ID. Reject duplicate fields before mapping. No fallback.
- [ ] Write the editor JSON beside the generated pin under ignored `artifacts/dev-certificate/` using 127.0.0.1, 7443, that pin and dev. Keep the PFX separate. Test generation in a disposable directory with a copy of the script so existing certificates stay intact.
- [ ] Run `Invoke-GameCheck ClientCore.Tests RankedConfigTests` and the isolated `pwsh tools/dev_certificate.ps1`. Require matching pin.txt and JSON pin, four fields and zero errors.
- [ ] Commit `feat(client-core): validate ranked endpoint and generate editor config`.

### Task 2 — Resolve friends and personas on the Steam pump

**Files** — Create `C/ISteamSocial.cs`, `U/PlayerLabelsTests.cs`. Edit `S/{ISteamClientApi,SteamworksClientApi,SteamworksIdentity}.cs`, `V/SteamworksIdentityTests.cs`.

**Interfaces** — Leave ISteamIdentity unchanged. Have SteamworksIdentity implement ISteamSocial. Add `ISteamSocial.GetImmediateFriendsAsync(CancellationToken token) -> Task<ulong[]>` and `GetNameAsync(ulong steamId, CancellationToken token) -> Task<string?>`. Add `PlayerLabels.For(ulong id, string? name) -> string`. Extend ISteamClientApi with `int ImmediateFriendCount()`, `ulong ImmediateFriendAt(int index)`, `string PersonaName(ulong id)`, `bool RequestName(ulong id)`.

- [ ] Write `Social_calls_run_only_on_identity_pump` using the existing fake. Assert `Assert.False(friends.IsCompleted);` before Pump, then `Assert.Equal(expected, await friends); Assert.All(callThreads, t => Assert.Equal(pumpThread, t));`. Include Steam signed out, count -1, empty list, immediate cache hit, uncached non-friend, timeout, cancellation and disposal.
- [ ] Write `Unknown_names_are_bounded_and_literal`. Assert `Assert.InRange(peakRequests, 1, 8); Assert.Equal("Player · 4821", PlayerLabels.For(14821, null)); Assert.Equal("[b]AB", PlayerLabels.For(7, "[b]A\n\tB"));`. Check invalid Unicode controls and empty/unknown names.
- [ ] Run `Invoke-GameCheck ClientCore.Steam.Tests SteamworksIdentityTests` and `Invoke-GameCheck ClientCore.Tests PlayerLabelsTests`. Expect missing social API.
- [ ] Wrap [ISteamFriends](https://partner.steamgames.com/doc/api/ISteamFriends) immediate flag count/index access, local and friend persona reads and name-only RequestUserInformation. Enqueue work on the existing 10 ms pump. Treat negative count as unavailable and zero as successful empty. Preserve the ticket timeout and callback path.
- [ ] Keep at most eight outstanding uncached name requests, coalesce by ID and recheck from the pump until a known name or 2 s deadline. Complete continuations asynchronously. Cancel queued and pending requests on disposal and prevent callbacks after shutdown. Strip controls, line separators and bidi control codes, trim, and fall back to the last four decimal digits. Use plain labels in Task 9.
- [ ] Run both focused commands again. Require green with no native runtime installed.
- [ ] Commit `feat(steam): resolve friends and player names on the identity pump`.

### Task 3 — Preserve settlement and countdown metadata

**Files** — Edit `C/{RankedSessionClient,RankedConnection}.cs`, `U/{RankedSessionTests,RankedConnectionTests}.cs`. Create `C/RankedSettlement.cs`.

**Interfaces** — Extend `RankedSessionClient(RankedConnection connection, ISessionClock clock, bool awaitStop = false)`. Expose `RankedSettlement? Settlement` with `(long RoundId, bool NewBest, int? Rank)`, `bool StopPending`, `int? CountdownSeconds`, `string? ClosingCode` and `RankedConnection.HasRttSample` (bool). Keep ISessionClient, SessionResultDto and the existing event types.

- [ ] Write `Metadata_is_visible_inside_Completed_and_reset_on_start` using FakeRankedTransport.Deliver. Assert `Assert.Equal(new RankedSettlement(0, true, 3), observedInCallback); Assert.Null(session.Settlement);` after next Start. Reject stale completion and duplicate delivery. Cover no best and abort.
- [ ] Write `Stop_before_start_waits_for_matching_end`. Stop twice before ID 0, deliver roundStarting, then a completion. Assert `Assert.Equal(0L, Assert.Single(stops).RoundId); Assert.Single(completions); Assert.False(session.StopPending);`. Repeat with a refused start, matching abort, old ID, shots after stop, default bot mode and a queued close before a matching end.
- [ ] Write `Countdown_uses_receipt_and_never_arms_input`. For 3000 ms at elapsed 0, 999, 1000, 2999 and 3000 ms assert `Assert.Equal(new int?[] { 3, 3, 2, 1, null }, values); Assert.Equal(SessionPhase.Countdown, session.Phase);`. Assert `Assert.True(connection.HasRttSample);` after a zero-ms sample.
- [ ] Run `Invoke-GameCheck ClientCore.Tests "RankedSessionTests|RankedConnectionTests"`. Expect missing metadata.
- [ ] Record monotonic receipt and CountdownMs in Apply. Use the ceiling of positive remaining microseconds divided by 1,000,000. Set the sample flag in OnReceived and keep ping replies immediate. Preserve the current phase until a real server target arrives.
- [ ] With awaitStop enabled keep the matching round live for settlement while blocking input. Remember the first reason, send once when the ID is known, wait for the matching terminal or refusal, and suppress stale replies. Keep the existing local abort suppression for default callers.
- [ ] Drain the batch before applying closing errors in game mode. Retain a safe ClosingCode even while idle. Matching terminal wins, setting ranked metadata before Completed and clearing pending stop. Clear settlement on Start. Keep error codes available for Task 6, including saveFailed, saveUnconfirmed and recoverable start busy.
- [ ] Rerun the focused command and `Invoke-GameCheck Ranked.IntegrationTests RoundWiringTests`. Expect both stop policies green.
- [ ] Commit `feat(client-core): retain ranked settlement and await game stops`.

### Task 4 — Own sign-in, cancellation and teardown across screens

**Files** — Create `C/{RankedCoordinator,RankedEnvironment,RankedNotice}.cs`, `U/{RankedCoordinatorTests,ScriptedRankedEnvironment}.cs`. Edit `C/{RankedSignInException,RankedConnection}.cs`, `S/SteamworksIdentity.cs`, `V/SteamworksIdentityTests.cs`, `U/RankedConnectionTests.cs`.

**Interfaces** — Add `IRankedEnvironment` with `RankedConfig ReadConfig()`, `IRankedIdentity StartIdentity()`, `IRankedTransport CreateTransport(ISessionClock clock)`. IRankedIdentity combines ISteamIdentity, ISteamSocial and IDisposable. Implement it on SteamworksIdentity. Produce `RankedCoordinator(IRankedEnvironment environment, ISessionClock clock, string protectionStatus)` exposing `void Open()`, `void Leave()`, `void Pump()`, `ValueTask DisposeAsync()`, `long AttemptId`, `RankedView View`, `RankedNotice? Notice` and `event Action? Changed`. Views are Closed, SigningIn, Lobby, Round, Official and Problem. Notice fields are `string Title, string Detail, bool Retry`.

- [ ] Write `Cancelled_sign_in_cannot_replace_practice`. Hold config, native initialization, ticket and welcome in turn. Leave, complete the old step and pump. Assert `Assert.Equal(RankedView.Closed, app.View); Assert.Empty(lateRoutes); Assert.Equal(1, maxLiveIdentities);`. On retry after ticket issue assert `Assert.Equal(new[] { "cancel", "shutdown", "start" }, lifecycle);` for the transition. Include repeated Leave, failure and quit.
- [ ] Write `Failures_are_typed_and_private`. Assert `Assert.Equal("Your game is out of date.", version.Title); Assert.Equal("The server key doesn’t match this build.", pin.Title); Assert.False(pin.Retry); Assert.DoesNotContain(rawMessage, notice.Detail);`. Assert no identity or transport created on bad config. Check the entire mapping below.
- [ ] Run `Invoke-GameCheck ClientCore.Tests "RankedCoordinatorTests|RankedConnectionTests"`. Expect missing coordinator or ambiguous errors.
- [ ] Define `SteamSignedOutException` in RankedEnvironment.cs and use it on both LoggedOn checks. In SignInAsync map this to `RankedSignInException.SignedOut` and other ticket failures to `RankedSignInException.TicketFailed`. Preserve pin mismatch, timeout and caller cancellation behavior. Adjust existing precise exception tests. Translate Steam initialization failures at the adapter boundary to `RankedEnvironmentException(string code)` in RankedEnvironment.cs using `missingRuntime`, `steamClosed` or `authenticationUnavailable`. Match only codes or types. Use these titles, always offering Main menu.

| Condition | Display | Retry |
|---|---|---|
| Missing or invalid file | Ranked server configuration is missing or invalid. | Yes |
| Missing native library or incompatible Steam runtime | Steam files are missing or incompatible. | Yes |
| Steam closed or signed out | Open Steam and sign in to play Ranked. | Yes |
| Connection failed or timed out | Couldn’t reach the ranked server. | Yes |
| Ticket refused, authFailed or unavailable authentication | Steam authentication is unavailable. | Yes |
| Sign-in busy / blocked | Ranked server full. / Ranked access is blocked. | Yes / No |
| replaced / serverShutdown | Signed in elsewhere. / Ranked server is stopping. | Yes |
| versionMismatch / pinMismatch | Exact titles in the test above | No |

- [ ] Serialize cleanup and initialization off the frame loop. Increment attempt ID before leaving or retrying. Read config, start one identity, create transport and RankedConnection, then call `SignInAsync(endpoint, identity, buildId, protectionStatus, token)`. Use the existing sign-in timeout. Publish only to a main-thread queue tagged by attempt. Dispose late arrivals.
- [ ] Pump accepts a matching welcome and constructs one Task 3 session with awaitStop true plus one Plan 3 LeaderboardClient. Leave invalidates navigation immediately, unsubscribes, cancels and disposes session, connection (ticket cancellation and transport) then identity. Await cleanup before another attempt. Make quit cleanup idempotent. Never retain the raw exception as UI state.
- [ ] Run both Task 4 ClientCore suites and `Invoke-GameCheck ClientCore.Steam.Tests SteamworksIdentityTests`. Require zero late transitions and exactly one active session pump.
- [ ] Commit `feat(client-core): own ranked sign-in and cancellation across views`.

### Task 5 — Select and refresh one complete board

**Files** — Create `C/RankedLobby.cs`, `U/RankedLobbyTests.cs`. Edit `C/RankedCoordinator.cs`, `U/ScriptedRankedEnvironment.cs`.

**Interfaces** — Consume Plan 3 `LeaderboardClient.Begin(ulong[]? friends) -> int`, `BoardReply? Pump()`, `bool Pending`. Expose `RankedCoordinator.Lobby` of type RankedLobby, `void Select(string kind)`, `void Refresh()`. RankedLobby exposes `string Kind`, `bool Loading`, `bool CanPlay`, `BestEntryDto? Best`, `LeaderboardEntryDto[] Entries`, `string Status`, `string FriendNote`, `ulong SteamId`, `int? PingMs` and `string Name(ulong id)`.

- [ ] Write `Last_selection_wins_without_mixed_rows`. Queue Top, Friends, Refresh, Top and Friends while Top is pending. Complete Top and deliver a stale name. Assert `Assert.Equal(new[] { "top", "friends" }, queryKinds); Assert.Empty(lobby.Entries); Assert.False(lobby.CanPlay);` until Friends completes. Verify own rank 1001 outside Top, own row disappearing, no polling and login best before any page.
- [ ] Write `Friends_are_a_bounded_global_filter` with self, duplicates and 273 unique others. Assert `Assert.Equal(sortedOthers.Take(250), sentIds); Assert.Equal("Showing 250 of 273 friends", lobby.FriendNote); Assert.Equal(1001, lobby.Entries[0].Rank);`. Test unavailable friends, empty replies, busy retaining prior rows, malformed pages and a timeout at exactly 5,000,000 µs.
- [ ] Run `Invoke-GameCheck ClientCore.Tests RankedLobbyTests`. Expect missing lobby.
- [ ] Start Top on welcome. Seed best immediately, read nullable ping and local persona. Allow one lookup at a time and coalesce changes to one trailing selection. Tag work with attempt, selection and Steam ID. Discard stale updates. Cache only the latest complete view per tab in memory. Swap entries and own best together, including null.
- [ ] Query immediate friends only on Friends, exclude self, distinct and sort numeric ascending, send at most 250. Use Task 2 labels with bounded concurrent fetches for the active view. Keep unavailable social lookup separate from zero ranked entries. Do not persist filters or send names.
- [ ] Disable Play while outstanding. Consume received replies before checking deadlines. A 5 s incomplete board or invalid current reply closes that attempt and offers reconnect. Matching busy keeps the last complete tab or an empty placeholder with “Leaderboard busy. Try Refresh.” Social failure leaves Top and Play available. Allow manual refresh and refresh on every lobby return.
- [ ] Rerun `Invoke-GameCheck ClientCore.Tests "RankedLobbyTests|LeaderboardClientTests"`. Require green through 13 pages and stale work.
- [ ] Commit `feat(client-core): coordinate Top 100 and Friends refreshes`.

### Task 6 — Decide round outcomes once per frame

**Files** — Create `C/RankedRoundFlow.cs`, `U/RankedRoundFlowTests.cs`. Edit `C/RankedCoordinator.cs`, `U/ScriptedRankedEnvironment.cs`.

**Interfaces** — Use the single Task 3 session. Expose `RankedCoordinator.Play() -> bool`, `void Interrupt(StopReason reason)`, `void ShowBoard()`, `RankedRoundFlow Round` and `RankedOfficial? Official` with `(SessionResultDto Result, RankedSettlement Settlement)`. Round exposes `ISessionClient Session`, `SessionSnapshot? Presented`, `bool CanShoot`, `bool Waiting`, `bool Stopping`, `bool Interrupted`, `int? CountdownSeconds` and `SessionPhase Phase`.

- [ ] Write `Double_play_starts_fixed_chaos_once`. Assert `Assert.True(app.Play()); Assert.False(app.Play()); Assert.Single(starts); Assert.Equal("chaos_click_v1", request.RulesetId); Assert.Null(request.CustomRules);`. Repeat while loading and stopping. Exercise restart before the ID, start busy, Escape, abort and completion winning over a pending restart.
- [ ] Write `Finalization_retains_first_interruption`. At local tick 7200 assert `Assert.True(round.Waiting); Assert.False(round.CanShoot); Assert.Null(app.Official);`. Send focus loss then resize then late target. Assert `Assert.Equal("focusLoss", Assert.Single(stops).Reason); Assert.False(round.CanShoot);`. Repeat with no interruption, display change first and committed result instead of target.
- [ ] Write `Received_terminal_precedes_timeout_or_close`. At 10,000,000 µs deliver an end alongside serverShutdown. Assert `Assert.Equal(RankedView.Official, app.View); Assert.Equal(id, app.Official!.Result.RoundId);`. Without end assert `Assert.Equal("Result unconfirmed", notice.Title); Assert.Null(app.Official);`. Exercise the table below and a stale end after a new start.
- [ ] Run `Invoke-GameCheck ClientCore.Tests RankedRoundFlowTests`. Expect missing round flow.
- [ ] Implement Play using `PracticeRequests.For(PracticeMode.Chaos)` with defaults only. Gate on connection, active view and lobby readiness. Reset metadata, interruption and pending actions per round. Use session snapshots. Accept shots only while Running with a displayed target and no stop. Stop exactly once for Restart, Menu, FocusLoss or DisplayChange during preparation, countdown or play. Allow automatic restart only after a matching abort on a healthy connection.
- [ ] In finalization hide the target, reject shots and restart, remember the first focus/display interruption even after focus returns. On an uninterrupted target resume normal play. Otherwise send the remembered stop before permitting any input. Bound stop and finalization waits independently at 10 s from entry using ISessionClock. Explicit exit from Ranked leaves immediately.
- [ ] Apply one transition after draining the session and board queues. Read terminal metadata before routing. A confirmed outcome remains visible after disconnect. Reconnect on the next online action if needed. Use these decisions.

| Incoming event | Transition |
|---|---|
| Matching completion | Official with the exact server fields. Play again starts once. Leaderboard returns to refreshed Top. |
| Abort or start refusal | Explain in Lobby, refresh and retain existing best until the reply. On closed session require fresh sign-in. A matching abort still takes precedence over close. |
| saveFailed | Problem with “Couldn’t save this round” and “The server couldn’t save your result. This round won’t count toward your best.” |
| saveUnconfirmed, lost connection while waiting or 10 s wait | Problem with “Result unconfirmed” and “Reconnect to check your best and rank.” Include a safe specific closure reason beneath it when available. |
| replaced, authFailed, serverShutdown during play | Stop input, explain the specific interruption and offer reconnect. While awaiting confirmation use the unconfirmed rule above. |
| leaderboardBusy | Settle only the matching lobby request. No round transition. |

- [ ] Run `Invoke-GameCheck ClientCore.Tests "RankedRoundFlowTests|RankedSessionTests|RankedLobbyTests"`. Expect one outcome per round and no resubmission.
- [ ] Commit `feat(client-core): settle ranked interruptions and official results`.

### Task 7 — Exercise the coordinator against a durable loopback host

**Files** — Create `I/{RankedGameTests,LoopbackRankedEnvironment}.cs`. Use Plan 3's `H/TestServer.cs` and `H/GatedRoundStore.cs` fixtures.

**Interfaces** — Implement Task 4 IRankedEnvironment with a fake ticket, social answers and either `ChannelRankedTransport(ISessionClock)` or the existing WSS transport. Use Plan 3 `TestServer.StartAsync(roundStore: store)`, RankedDatabase, RankedStore and AdminCommand.Run.

- [ ] Write `Game_waits_for_durable_end_then_refreshes`. Use a real countdown and one full no-input round, gated at Save. Assert `Assert.Null(app.Official); Assert.True(app.Round.Waiting);` while gated, then `Assert.True(app.Official!.Settlement.NewBest); Assert.Equal(1, app.Official.Settlement.Rank); Assert.Equal(0, app.Official.Result.Score);`. Reopen the same test database and assert login and Top match.
- [ ] Write `Unconfirmed_disconnect_never_submits_again`. Wrap the test IRankedTransport, hold the real terminal while the app reaches Waiting, then close without forwarding it. Keep the writer's committed pair. Assert `Assert.Equal(1, store.Submissions); Assert.Null(app.Official); Assert.Equal("Result unconfirmed", app.Notice!.Title);`. On reconnect a visible best never recreates a prior result screen. Include WSS abort and channel-bound Friends with a caller excluded from its own filter.
- [ ] Run `Invoke-GameCheck Ranked.IntegrationTests RankedGameTests`. Expect missing loopback environment.
- [ ] Implement LoopbackRankedEnvironment with a fresh identity and transport per Open. Use the host's certificate pin. Wrap `FakeSteamIdentity` for tickets. Use `WebSocketRankedTransport(ISessionClock)` for the WSS scenario. Supply explicit gates for the tests that need them. Drive coordinator Pump from one test loop with a 150 s watchdog per full-round case. Use explicit barriers for save and loss, no timing guesses. Verify stored records through the local CLI path.
- [ ] Rerun the focused command. Require actual persisted results on temporary files and no reliance on a running Steam client.
- [ ] Commit `test(ranked): prove game settlement against the durable server`.

### Task 8 — Compose lazy game services and measure exports

**Files** — Create `A/GameRankedEnvironment.cs`, `G/SmokeRankedEnvironment.cs`. Edit `client/{PrecisionArena.Client.csproj,PrecisionArena.Client.sln,features/menu/MainMenu.cs}`, `A/{Main,SceneRouter}.cs`, `G/SmokeTest.cs`, `U/ArchitectureTests.cs`, `V/ArchitectureTests.cs`, `tools/export_allowlist.json`, `research/export_inventory.md`.

**Interfaces** — Implement IRankedEnvironment using Task 1 Read, SteamworksIdentity.Start and ChannelRankedTransport. Add `Main.Ranked` (RankedCoordinator), `Main.RankedEnvironmentOverride` (nullable IRankedEnvironment) and `Main.BeginRankedShutdown() -> Task`. Only Main pumps the coordinator, once per frame.

- [ ] Replace both project prohibition assertions in U and the one in V with exact game project references and checks for isolated core assemblies. Assert `Assert.Contains("PrecisionArena.ClientCore.Steam.csproj", project); Assert.Contains("PrecisionArena.ClientCore.Channel.csproj", project); Assert.DoesNotContain("Steamworks.NET", project);`. Preserve restrictions on direct native packages, server, Godot and shared libraries.
- [ ] Add `PracticeLaunchNeverStartsRanked` to SmokeTest using a counter-only override. Assert `Check(fake.ConfigReads == 0 && fake.IdentityStarts == 0 && fake.Connections == 0, "practice initialized Ranked");` after menu, practice, history and exit. In Debug count Main's coordinator Pump calls per engine frame for Task 11.
- [ ] Run both `Invoke-GameCheck ClientCore.Tests ArchitectureTests` and `Invoke-GameCheck ClientCore.Steam.Tests ArchitectureTests`. Expect missing game references. Run smoke for the missing injection point.
- [ ] Add the two project references and map both in the client solution like ClientCore. In GameRankedEnvironment capture `OS.GetExecutablePath()` directory or editor-only `ProjectSettings.GlobalizePath("res://../artifacts/dev-certificate")` on the main thread. Defer file reads, native startup and transport creation until Open. Convert SteamStartException.Failure to Task 4 categories. Use the existing protection status provider claim without details.
- [ ] Construct the idle coordinator once in Main. Call Pump before the existing diagnostics early return. Route the current direct menu Quit and OS close through BeginRankedShutdown. Observe cleanup before calling GetTree().Quit(). Retain idempotent exit-tree cleanup. Restrict the fake and scripted data to diagnostics, excluded by ExportRelease and pack settings.
- [ ] Run `pwsh tools/export_windows.ps1 -Configuration Debug` and `pwsh tools/export_windows.ps1 -Configuration Release` without Valve natives. Inspect each generated inventory and check report in artifacts. Account for the two adapters, Steamworks.NET and BouncyCastle in exact file and assembly sets for each configuration. Record measured names in research. Reject unexpected dependencies, native files and release diagnostics. Keep the strict checker and avoid broad DLL patterns.
- [ ] Repeat both architecture commands, smoke and both exports. Require zero allowlist violations, clean launch and `M2 OK`. Report missing Godot or export templates explicitly. Never guess allowlist entries.
- [ ] Commit `feat(godot): compose ranked services lazily and verify managed exports`.

### Task 9 — Build sign-in and the side-by-side lobby

**Files** — Create `R/{RankedLobbyScreen,StandingsTable}.cs`. Edit `A/SceneRouter.cs`, `G/{SmokeTest,SmokeRankedEnvironment}.cs`. Use the [side-by-side preview](../specs/2026-12-21-ranked-godot-mockups/ranked.html).

**Interfaces** — Add `SceneRouter.ShowRankedLobby(RankedCoordinator app) -> void`, `RankedLobbyScreen.Init(SceneRouter router, RankedCoordinator app) -> void` and `StandingsTable.Apply(RankedLobby lobby) -> void`. Use Task 4 Changed and Task 5 properties. Invoke the route directly from smoke until Task 11 connects the menu.

- [ ] Add `RankedLobbyNavigation` in SmokeTest. Script a cancelled sign-in, rejected pin, retry, no best, rank 1001, empty and full boards, long names and late tab change. Assert `Check(play.GlobalPosition.X < table.GlobalPosition.X, "Play must be left of standings"); Check(ownMarker.Text == "YOU", "missing own marker");`. After scrolling assert `Check(play.GlobalPosition == before && header.GlobalPosition == headerBefore, "fixed controls moved");`. Check keyboard selection, focus ring and Back.
- [ ] Run `pwsh tools/smoke.ps1`. Expect missing route.
- [ ] Show “Signing in…” and immediate Main menu. Render Task 4 failures from typed notices with Retry only when offered. Route changes deferred, checking attempt and view again at replacement. Unsubscribe on tree exit.
- [ ] Centre a 1600-unit pair with 520 left, 48 gap and 1032 right. On the left show Ranked, Chaos, persona, ping (dash until sampled), best, global rank, “Play Ranked Chaos” and Main menu. Show dashes and “Complete a round to get ranked.” without a best. Use the gradient action and the existing outlined buttons.
- [ ] Keep Top 100 and Friends tabs, Rank / Player / Score / Misses header and Refresh footer fixed. Scroll only rows. Right-align numbers. Render literal one-line ellipsized names, cyan YOU and magenta selected tab. Show loading for the selected view, truncation note and the exact states “No ranked rounds yet”, “No friends have ranked yet” or “Steam friends unavailable”. Support mouse, visible keyboard focus and Back. No sample names or preview controls in release.
- [ ] Rerun smoke. Require fixed controls, no leaked subscriptions and Play disabled only when the active operation prevents it.
- [ ] Commit `feat(godot): show ranked sign-in and side-by-side standings`.

### Task 10 — Run the ranked arena without owning its session

**Files** — Create `R/RankedRoundScreen.cs`. Edit `A/{Main,SceneRouter}.cs`, `client/features/hud/Hud.cs`, `G/{SmokeTest,SmokeRankedEnvironment}.cs`.

**Interfaces** — Add `SceneRouter.ShowRankedRound(RankedCoordinator app) -> void`, `RankedRoundScreen.Init(SceneRouter router, AppServices services, RankedCoordinator app) -> void` and `Hud.ApplyRanked(SessionSnapshot snapshot, PublicRulesetDto rules, int? countdownSeconds, int? pingMs) -> void`. Reuse Task 6 Round and `InputRouter.Init(ISessionClient, ISessionClock, ArenaView, PracticePointer, Func<SessionSnapshot?>, RoundDiagnostics?)`.

- [ ] Add `RankedArenaLifecycle` to SmokeTest. Script countdown, first target, local prediction, miss, late target, focus, resize, Escape and restart. Assert `Check(router.Submitted == 0, "countdown accepted input"); Check(!pointer.Captured && !target.Visible, "waiting captured aim"); Check(Input.UseAccumulatedInput == saved, "input settings leaked");`. Verify F11 suppression, one stop, no fabricated score and recapture only on an uninterrupted resume.
- [ ] Run smoke. Expect missing ranked arena.
- [ ] Compose ArenaView, PracticePointer, InputRouter, FeedbackAudio and Hud. Use the app's session and current cursor settings. Pass a null tap and diagnostics. Supply a snapshot to InputRouter only when CanShoot. Reuse ShotRequestFactory through that router. Draw the shared grid and orange target, play existing countdown and decision sounds. No SessionController or local recorder.
- [ ] Keep Hud.Apply for practice. Share its rendering with ApplyRanked using a presentation-only countdown override, RANKED, Chaos and ping at left, centred timer and existing counters. Follow the server snapshot tick, hold while hidden and update values only from decisions. Hide the target and show “Waiting for the official result” during finalization. Give an explicit Menu action.
- [ ] Route focus loss, size changes, Escape and Restart through Interrupt. Guard F11 in Main from preparation through settlement. Release pointer immediately on interruption, waiting, failure and exit. Restore the previous accumulated-input setting. Unsubscribe view callbacks without pumping or disposing the app-owned session.
- [ ] Rerun smoke. Require the new scenarios and original practice input, countdown, resize, diagnostics and history tests to pass.
- [ ] Commit `feat(godot): play server-owned Chaos with the shared arena`.

### Task 11 — Connect the menu, official results and recovery screens

**Files** — Create `R/RankedResultScreen.cs`. Edit `client/features/menu/MainMenu.cs`, `A/{Main,SceneRouter}.cs`, `G/{SmokeTest,SmokeRankedEnvironment}.cs`, `tools/ui_screenshots.ps1`.

**Interfaces** — Add `SceneRouter.OpenRanked() -> void`, `SceneRouter.ShowRankedResult(RankedCoordinator app) -> void`, `RankedResultScreen.Init(SceneRouter router, RankedCoordinator app) -> void`. Main maps Task 4 view changes to Tasks 9–11 routes. Let one screen handle Official and result-related Problem states.

- [ ] Add `RankedEndToEnd` to SmokeTest. Select custom practice, sign in twice with one cancelled attempt, play, finish, reopen the board and return to offline practice. Assert `Check(fake.MaxLiveIdentities == 1 && framePumpCount == 1, "duplicate ranked lifetime"); Check(historyAfter == historyBefore, "ranked changed practice history");` with history and archive snapshots compared by content. Test missing library and missing endpoint, complete then close, no rank, lower score and both save errors. For either error assert `Check(!score.Visible && !badge.Visible && !rank.Visible, "unconfirmed score shown");`.
- [ ] Run smoke. Expect missing Ranked button or route.
- [ ] Keep centred toggles and the custom note. Label the primary button “Start practice”, put outlined “Ranked” beside it and retain History, Settings and Quit below. Open through the coordinator. Replace screens only on view transitions. Guard deferred callbacks by active attempt and destination. Leave invalidates navigation before going to Main menu.
- [ ] Render “Ranked — official” only for a matching completion. Use DisplayFormat for score, accuracy, median and mean, plus hits, misses and expired. Show “NEW PERSONAL BEST” only for NewBest and global rank only when present. Wire Play again, Leaderboard and Menu. Use Task 6 copy verbatim on failure, offer Back to Ranked via a new sign-in and Menu. Keep practice ResultsScreen and RecordFor out of this flow.
- [ ] Add captures `ranked-signin`, `ranked-top`, `ranked-friends`, `ranked-countdown`, `ranked-round`, `ranked-wait`, `ranked-official`, `ranked-save-failed` and `ranked-unconfirmed` to both screenshot lists alongside the six existing views. Include long names, four-digit ranks and keyboard focus in scripted states.
- [ ] Run `pwsh tools/smoke.ps1` and `pwsh tools/ui_screenshots.ps1`. Inspect the 15 views at each approved size in `artifacts/ui/`. Require 30 current captures, readable columns, no clipped actions or overlap, the chosen layout and unchanged practice screens. Correct layout and repeat before acceptance.
- [ ] Commit `feat(godot): connect Ranked entry results and recovery`.

### Task 12 — Package an opt-in Windows playtest and prepare owner checks

**Files** — Create `tools/DevTools/Exports/RankedPackage.cs`, `tests/DevTools.Tests/RankedPackageTests.cs`, `tools/test_ranked_package.ps1`. Edit `tools/DevTools/Cli.cs`, `tools/package_playtest.ps1`, `tools/playtest/{HOW-TO-PLAYTEST.txt,README.md}`, `docs/phase_2_test_checklist.md`.

**Interfaces** — Add `-Ranked -ServerHost <name> -ServerPort <int> -ServerPin <hex>` alongside existing BuildId and Force. Add DevTools `check-ranked-package <archive> --baseline <zip> --build-id <id>` using `RankedPackage.Check(string archive, string baseline, string buildId) -> IReadOnlyList<Violation>`, Task 1 Parse and the existing CLI exit codes.

- [ ] Write `Ranked_package_keeps_only_verified_files` using disposable miniature archives and a test-only expected digest input to the internal comparison helper. Assert `Assert.Empty(valid); Assert.Contains(badHash, v => v.Path == "steam_api64.dll"); Assert.NotEmpty(unexpectedPfx); Assert.NotEmpty(changedGameFile);`. Test missing files, duplicate/case aliases, traversal, bad pin, wrong app/build IDs, logs and an extra executable. Production CLI always uses the manifest digest.
- [ ] In `tools/test_ranked_package.ps1` add the Windows-only rehearsal `-BuildId <id> -ServerPin <pin>`. Copy the packaging inputs to a disposable fixture with its own artifacts tree. Invoke the script from another working directory. Compare both modes before and after replacing only the ranked package. Assert `if ($practicePath -eq $rankedPath -or $before -ne $after) { throw 'Practice archive changed' }` using practice SHA-256 values. Verify missing SDK, incomplete switches, dirty or altered baseline and an excessive path fail. Keep xUnit fixtures independent of native files and Godot.
- [ ] Run `Invoke-GameCheck DevTools.Tests RankedPackageTests`. Expect missing checker. On Windows with a disposable preserved build also run the rehearsal and expect an unrecognized Ranked switch.
- [ ] Keep plain `pwsh tools/package_playtest.ps1` unchanged. Retain the checked clean preserved export and its recorded SHA-256. Stage ranked packages separately in `artifacts/ranked-playtest/<BuildId>/` with a distinct Ranked filename. Validate BuildId as a single existing baseline directory name, check resolved paths before Force and restrict replacement to the selected package.
- [ ] Add only the verified SDK file from `PRECISION_ARENA_STEAMWORKS/win64/steam_api64.dll` (SHA-256 `e6d9bafb9a41e42fba7b21553db49f8719027af3f0deb23ff86cfc44d60e776d` from the [manifest](../../toolchain-manifest.md)), `steam_appid.txt` containing 480 and `ranked_server.json` with the declared host, port, pin and preserved build ID. Write them beside the executable. Preserve the two existing playtest support files and keep instructions specific to the selected mode.
- [ ] In the checker require a one-to-one match against preserved game files and their hashes, exactly the two support files and three ranked additions. Validate config with the game's parser, including preserved build ID. In PowerShell compare host, port and pin from the archive to the requested inputs. Reject extras, including private files. Retain the 220-character extracted path ceiling, clean headless launch with M2 OK, final zip checksum and explicit failure for missing prerequisites.
- [ ] Rerun `Invoke-GameCheck DevTools.Tests "RankedPackageTests|CliTests|ExportCheckerTests"` plus `pwsh tools/test.ps1` and the matching Linux CI tests. Require passing locked builds, coverage gates and network gate compilation. Rerun Windows smoke and both export checks after all UI work.
- [ ] Add unchecked owner rows for a packaged Steam sign-in, first score, official result and board, lower score retaining best rank, restart recovery, comparison of Top 100 with Friends and offline practice with unchanged history. Preserve earlier outcomes and leave S2, S3, S5, an account without the App ID 480 license and internet testing separate.
- [ ] Commit `feat(playtest): validate a separate Windows Ranked package`.
- [ ] From that clean commit run the following local rehearsal with a disposable development endpoint and the pinned SDK where available. Verify both PLAYTEST PASS lines, distinct paths, unchanged practice archive digest, matching checksum files and no live connections. Use a fresh preserved build for this check. Use a pre-existing dev pin if available. Otherwise run `pwsh tools/dev_certificate.ps1` in an isolated copy and point the pin read below at its output. Keep any generated credentials private. Report unmet prerequisites explicitly.

```powershell
pwsh tools/export_windows.ps1 -Configuration Release -Preserve
$build = (Get-Content artifacts/windows-x64-release.build-info.json -Raw | ConvertFrom-Json).buildId
pwsh tools/package_playtest.ps1 -BuildId $build
$pin = (Get-Content artifacts/dev-certificate/pin.txt -Raw).Trim()
pwsh tools/package_playtest.ps1 -Ranked -BuildId $build -ServerHost 127.0.0.1 -ServerPort 7443 -ServerPin $pin
pwsh tools/test_ranked_package.ps1 -BuildId $build -ServerPin $pin
```

## Handoff to the owner

Report the exact commit, build ID, local archive paths, endpoint, checksums, automated results, missing prerequisites and remaining unchecked rows. A loopback package targets a server on the same machine. Use a separately declared endpoint for other machines when hosting is ready. Leave the actual Steam rounds to the owner. Do not publish or send a package.
