# Live Steam rounds for Ranked Chaos

**Approved** · 2026-12-24 · Phase 2, plan 4 hosting · Based on [PR #23](https://github.com/Koh-Henry/PrecisionArena/pull/23) at `e62f70e`

[Implementation plan](../plans/2026-12-24-live-steam-rounds.md)

## The first session

Two friends sign in to Steam on separate networks and open the same Windows build. Each chooses **Ranked** → **Play Ranked Chaos** whenever ready. Their rounds can overlap or take place hours apart. Each can see the other’s best even when the other player is offline.

Suppose Alex scores 4,000 and Bailey later scores 4,500. With just these two players, each sees the following after refreshing.

| Player | Your best and global rank | Top 100 | Friends |
| --- | --- | --- | --- |
| Alex | 4,000 · #2 | #1 Bailey, #2 Alex | #1 Bailey |
| Bailey | 4,500 · #1 | #1 Bailey, #2 Alex | #2 Alex |

Alex’s next round scores 3,800. The result screen shows 3,800 and the board stays the same. When Alex beats Bailey with 4,600, both see Alex at #1 in **Top 100** on refresh. Bailey also sees Alex at #1 in **Friends**. Alex sees Bailey at #2 there.

## Approaches and scope

The owner chose the following rules for the first test.

- **Independent rounds on one board.** A synchronized match needs pairing, a common start and rules for a player leaving. Independent starts let a friend challenge yesterday’s best.
- **Open Steam admission.** Any eligible Steam account with the build can join, including someone who receives a forwarded copy. A server allowlist would limit participation to a maintained roster. Friends filters scores only.
- **Steam OK everywhere.** Require the same explicit verification locally and online so a local rehearsal exercises the real sign-in policy.

**Existing foundation.** Use one owner-operated Ubuntu LTS cloud host for the group. This keeps the home network private and lets friends play with the owner's PC off. This is a privately shared development build. Matchmaking, invitations, spectating, a Steam store release, extra modes, seasons, anti-cheat enforcement and a remote admin interface are out of scope.

**Proposal.** Start with an empty hosted database and a separate server key. Keep the local board, replay archive, backups and development certificate on the owner's PC. The hosted board uses the existing board ID and scoring rules. There is no migration, score upload or client choice of boards.

## What exists today

The [Ranked foundation](2026-11-27-ranked-foundation-design.md) and [Godot design](2026-12-21-ranked-godot-design.md) leave internet hosting and external acceptance to this milestone. A packaged Windows client has signed in through Steam, played a scored round on the round channel and produced verifiable stored replays on loopback. The [network gate](../../ranked-network-gate.md) used simulated links. Neither exercise demonstrates two independent internet players, real Friends standings or recovery on the cloud host.

The work adds limits before TLS, one Steam verification rule, a Linux release and recovery procedure, a package checked against the deployed endpoint, and evidence from real players. Preserve the [board rules](2026-12-21-ranked-storage-and-board-design.md) and round protocol.

## Player and server contract

1. **Connect.** Initialize the Steam integration only on opening Ranked. The packaged endpoint leads to pinned WSS at `/ranked/v1`. Reject a wrong key with no bypass and a wrong wire version with `versionMismatch` before verification. Use matching wire v3 binaries from one release. Earlier prototypes used incompatible v3 messages. A reported build ID is diagnostic only.
2. **Sign in.** The server validates the Steam session, applies blocks and admits one current connection per Steam ID. Sign-in returns the saved best and global rank, or an empty summary. A second successful sign-in with the same account replaces the first connection and aborts its active round.
3. **Play.** Each start has its own three-second countdown, secret round key, targets and clock. The server judges shots under `chaos_click_v1` with radius 32 and 7,200 ticks at 120 Hz. The 60 seconds exclude gaps between targets. Overlapping rounds share no gameplay state. A disconnect during active play aborts only that round. Rejoining starts in the lobby.
4. **Settle.** The host commits the round and its replay together. Only a confirmed completion earns an official result. Aborts stay off the board. Distinguish `saveFailed` from `saveUnconfirmed` or a lost acknowledgement. On uncertainty reconnect to check standings. Never resubmit or infer the fate of a particular round from the best alone.
5. **Compare.** One best per eligible player, ordered by score descending, misses ascending, then earliest stored. Refresh on lobby entry, return, tab switch or **Refresh**. Replace the rows and personal summary together after the full reply. Concurrent finishes may show different ranks at commit. After both commits, fresh reads must agree. Friends excludes self, uses up to 250 immediate Steam friends and retains global ranks. Names resolve locally. A failed social lookup leaves Top 100 and Play available.

[ADR-0003](../../decisions/0003-ranked-server-dotnet-round-channel.md) governs transport and [ADR-0004](../../decisions/0004-ranked-durable-results.md) governs durable results. WSS carries the lobby and board. The same pinned public key protects DTLS on UDP. Ordinary channel unavailability before binding permits WSS rounds that still count. A key mismatch stops the connection. After binding, never switch back to WSS for play. Ranked never writes to Local Practice history or bests. Practice remains available offline.

## One Steam rule everywhere

Require an explicit Steam `OK` on Windows and Linux. This supersedes the [earlier login design](2026-12-11-ranked-steam-login-and-hardening-design.md) only for `NoLicenseOrExpired` on test App ID 480. The original [Steam check](../../../research/steam_check.md) observed a licensed account. [Valve documents](https://partner.steamgames.com/doc/api/steam_api#EAuthSessionResponse) that this response can also indicate an expired ticket.

- Keep [App ID 480](https://partner.steamgames.com/doc/sdk/api/example) and the existing unadvertised game server. The [ticket validation callback](https://partner.steamgames.com/doc/features/auth) decides identity. Starting verification successfully is insufficient.
- [SteamIdentityVerifier](../../../server/PrecisionArena.Server/Identity/SteamIdentityVerifier.cs) owns that rule. Reject a pending sign-in with `authFailed` on timeout or any response other than `OK`. End its Steam session, create no player record and send no welcome. A subsequent non-OK for the accepted session withdraws it and aborts active play as `steamInvalid`. A game server losing contact with Steam denies new sign-ins while previously verified sessions continue unless withdrawn.
- Keep the existing block list and connection limits. Do not trust friend IDs, a build ID or possession of a zip as proof of identity. The shared test App ID establishes neither private membership nor fair play. A player unable to obtain Steam OK can still use Local Practice.

## Before accepting internet traffic

**Proposed hosting defaults.** One small Ubuntu LTS x64 instance, initially 1 vCPU and 1 GB RAM, within the foundation's target of $5–10 per month. Use a stable public IPv4 address or a DNS name with an A record. Defer dual-stack until both TCP and UDP address limits have an IPv6 policy. If either tester lacks IPv4 connectivity, revisit this choice before provisioning. No home port forwarding.

| Boundary | Required behavior |
| --- | --- |
| Network | Direct Kestrel on TCP 7443 and the round channel on UDP 7443, with the advertised port matching. Restrict SSH to the operator. Permit required outbound Steam access. Keep game ingress closed through setup and local checks. |
| Before TLS | [RankedServerHost](../../../server/PrecisionArena.Server/RankedServerHost.cs) currently counts connections at WebSocket admission. Add [Kestrel connection middleware](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/servers/kestrel/connection-middleware?view=aspnetcore-10.0) before `UseHttps`. Proposed limits are 8 open TCP sockets per IP, 96 total and a 10 s handshake deadline. This leaves room for normal WebSocket refusals. Refuse excess before TLS without a ranked reply. |
| Accounting | Reserve atomically by socket peer, normalize mapped IPv4 and group unknown addresses together. Hold through upgrade until connection exit. Release on every exit, including timeout, cancellation and failed upgrades. Remove empty entries. Bound idle HTTP and header waits. Keep the separate 4 per IP and 64 total WebSocket limits, 32 active rounds, UDP limits and existing storage admission. |
| Trust | Create a dedicated self-signed ECDSA P-256 certificate on the host. Keep the PFX, credentials, private logs and data outside releases. Export only the public key pin. Reuse it across ordinary upgrades. Key replacement requires a newly pinned package. A private zip still points at an internet-facing service. |

Add a Phase 2 section to the [threat model](../../../research/threat_model.md) before exposure. Cover shared App ID tickets, forwarded packages, users behind a shared IP, bounded resources, private replay and backup data, and residual denial-of-service risk. Continue to use local [admin commands](../../ranked-admin.md) for blocks, invalidation and erasure.

## Release and recovery

**Server.** Deliver `docs/ranked-server-runbook.md` and a Windows PowerShell deploy script. Publish self-contained `linux-x64` from the chosen clean release commit without changing lock files. Verify the [pinned toolchain and Steam files](../../toolchain-manifest.md), including `libsteam_api.so` and SteamCMD app 1007's `~/.steam/sdk64/steamclient.so` for the unprivileged service user. Stage and verify a versioned release over SSH before changing the running version. Keep one writer. The systemd service starts on boot and uses stable, absolute certificate and database paths. Allow an empty store only during explicit first setup. Check the expected store before every subsequent service start, including after a reboot. If it is missing or unrecognized, stay offline.

**Game.** Extend [packaging](../../../tools/package_playtest.ps1) and its [rehearsal](../../../tools/test_ranked_package.ps1) for a hosted zip. Check the final `ranked_server.json` against the approved cloud host, port, SHA-256 public key pin (64 lowercase hex digits) and build ID. Reject a loopback endpoint in a hosted zip. Preserve the export inventory, Steam DLL hash, `steam_appid.txt`, archive checksum, loopback workflow and offline package. Include no server state or secrets. The hosted guide says to verify, extract, sign in to Steam, launch, play and refresh. Testers never start a server or edit networking files. Explain that other players can see standings and the host retains Steam IDs, results and replays.

**Operations.** Back up before upgrades. Allow 120 seconds for systemd stop with the default 70-second drain plus 15-second margin. Confirm the old process exits before switching releases. Check database health, both listeners and Steam logon. Confirm a real client can sign in with access limited to the operator before opening both game ports to testers. On failure, close access and revert to the last compatible, OK-only release with the same data and key. If none exists, stay offline. Never silently fall back to an older authentication policy or reset the board.

**Backup and restore.** Schedule daily `admin backup`, keeping the last 14 verified backups in a restricted directory. Retain a protected off-host copy. Surface backup failures and low disk space in the service journal. For real recovery stop first and preserve the existing database with its sidecars. Follow the [restore procedure](../../ranked-admin.md) in a separate empty directory. Match `admin stats` to the selected snapshot and require zero failures from `admin verify all`. Recovery can lose scores earned since that snapshot.

**Proposal for moderation and erasure.** Have the operator track which snapshots are safe to restore in a protected off-host file containing only backup identifiers and status. Before a block, unblock, invalidation, undo or confirmed erasure, suspend restores from earlier snapshots. After the change, take and verify a fresh off-host backup before marking recovery available again. Retire earlier snapshots from recovery and remove pre-erasure copies from both locations. This can temporarily reduce the 14-backup history. If the host fails mid-change, keep service offline until a safe copy can be established.

## Acceptance

Add separate, initially unchecked rows to the [manual checklist](../../phase_2_test_checklist.md). Use a separate disposable database for automation, interruptions and moderation. Keep the hosted board for human play. Only a real remote run can pass the internet checks.

| Evidence | Pass condition |
| --- | --- |
| Automated before exposure | Replace the App ID 480 exception test. Cover `OK`, initial `NoLicenseOrExpired` with no player created, that same response after admission, timeout and cleanup. Exercise pre-TLS caps across same and different addresses, two players behind one address, slot recovery and existing WebSocket refusals. Run Windows and Linux suites, Godot smoke and exports. Reject a hosted archive with a mismatched endpoint or key. |
| Release rehearsal | Test a failed release, missing database, clean restart during a round, rollback and backup restore. Refuse new starts during drain and preserve an active round that finishes in time. Verify every stored replay. Prove an older snapshot cannot reintroduce an erased player. |
| Access rehearsal | Check Steam unavailable, game server offline, wrong key and offline practice. Track outstanding S and G rows separately. Leave S8’s unlicensed case pending unless observed. A first run alone does not establish license status. |
| Internet play | Two Windows PCs on separate networks, distinct Steam accounts that are friends and in each other's queried lists, same checked zip. Stagger starts so rounds overlap. Each lands shots, finishes independently and sees an official result. Confirm the remote friend used `channel`. Record a separate `wss` round with UDP unavailable before binding. It must count, but cannot prove UDP works. |
| Comparison | Both refresh Top 100 and Friends after both saves. Confirm the same global order, own summaries and friend entries. Demonstrate a lower retry and an improved best. Sign out one player and let the other compete. Reconnect and compare again after a clean server restart. Check replay verification and unchanged practice history. |
| Isolation | With disposable data, interrupt one active player while the other finishes. Only the interrupted round aborts. A lost acknowledgement during finalization stays unconfirmed. Check no duplicate save, no forged award and no reconnect into active play. |

Capture release ID, package checksum, date, transport, approximate ping, visible stalls or missed inputs, anonymized score comparisons and verification totals. Keep raw logs, IDs, addresses, tickets, keys and replays private. Pause rollout on unexpected sign-in failures, unexplained standings differences, failed replay checks or an unverified release.

**Left to the builder.** Choose internal types, script flags, filesystem layout and test fixtures. Provider, region near the players and an actual quote remain owner choices before rental. Rental, installation, deployment and sharing the build require separate owner approval.
