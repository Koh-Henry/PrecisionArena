# Ranked server administration

Run these commands on the server as the operator. They exit without starting Steam, loading the certificate or listening on any port. There is no remote administration endpoint.

## Select the database

Set `Ranked:DatabasePath` or its environment override `Ranked__DatabasePath` to the same absolute local file path for the server and every command. Create the parent directory first. Keep production data outside the publish tree so replacing the server binaries preserves the database, SQLite sidecars and maintenance lock. The [development example](../README.md#ranked-server-development) uses a disposable file.

Only normal server startup can initialize a database. It takes the exclusive maintenance lock before opening the file and holds it through shutdown. A missing setting, relative path, busy lock or failed initialization stops startup with exit code `1`. Check the path, permissions, running server and schema before retrying. The server never falls back to in-memory results. Admin commands refuse missing files and unknown schemas.

For development and explicit first setup, the default `Ranked:RequireExistingDatabase=false` allows startup to initialize a missing or zero-byte file. Set `Ranked__RequireExistingDatabase=true` on every hosted service start, including after a reboot. A missing file, zero-byte file or unrecognized schema stops startup before the server loads its certificate, starts Steam or listens for connections. An initialized board with zero players can reopen. If startup fails, check the configured path and restore a verified backup if necessary. Keep the guard enabled during recovery.

Restrict the database directory, backups and restore directories to the service account and trusted operators. On Linux the server creates owner-only files and tightens the permissions on a recognized database and its SQLite sidecars at startup. A verified backup is also owner-only. They contain Steam IDs, private decisions and replays with round keys. Use a single path for each database, including its adjacent lock and SQLite files. Avoid hard links. Keep credentials and personal details out of reasons. Shell history and process listings can capture arguments.

This PowerShell example uses an existing database and runs from the publish directory.

~~~powershell
$env:Ranked__DatabasePath = 'D:\ArenaData\ranked.db'
dotnet .\PrecisionArena.Server.dll admin stats
dotnet .\PrecisionArena.Server.dll admin verify all
~~~

## Upgrade and restart

Deploy the server and game with [ranked wire v3](decisions/0004-ranked-durable-results.md) together. Older builds receive `versionMismatch` on sign-in. Allow more than 85 seconds for the default graceful stop, including the round drain and final saves. Keep the same database path on restart. Run `admin stats` and `admin verify all` to check the retained records and replays.

An official result follows a committed save. The host logs the round ID and `saveFailed` for a definite failure or `saveUnconfirmed` if it cannot determine whether the commit succeeded. Check `admin verify <roundId>` before drawing conclusions from a missing acknowledgement. The host refuses new starts while storage is unhealthy and resumes after a successful write probe or restart.

## Admission and load

Each signed-in Steam ID can start ten rounds in quick succession. One start returns every three seconds up to that limit. Reconnecting keeps the allowance. A refused start consumes no credit. The server reserves two concurrent leaderboard reads across all sessions. Further queries receive a recoverable busy reply. Refresh to try again.

The host checks free space on the database volume before the first start. It rechecks disk space and refreshes blocks once a second. With less than 1 GiB available it refuses new rounds with `busy` and lets existing rounds finish. Freeing space lets play resume on the next successful check. A failed check keeps the last known decision and logs an error once per outage. If the initial disk check fails, starts wait for a successful check.

The defaults under `Ranked` are `RoundStartBurst=10`, `RoundStartIntervalMs=3000`, `StoreWatchIntervalMs=1000` and `MinFreeDiskMb=1024`. Set the last to zero to disable the disk reserve.

## Commands

Before a hosted change follow the [restore suspension procedure](#protect-moderation-and-erasure-during-recovery). Append one command to `PrecisionArena.Server admin`. Use the exact case shown. A Steam ID is a positive decimal integer through `18446744073709551615` with no sign, spaces or leading zeros. A round ID is a nonnegative decimal integer through `9223372036854775807`. Quote a multiword reason or path as one argument. Reasons must contain 1–200 characters with no control characters. Invalidation reserves the prefix `--` for options.

| Command | Effect |
| --- | --- |
| `stats` | Count players, blocks, completed and aborted rounds, invalidations and replays across all boards. `eligible` counts players with a visible best on the current board. |
| `verify <roundId>`, `verify all` or `verify --all` | Check stored replay pairs, hashes, metadata and replayed results, including hidden rounds. `verify all` continues past mismatches. Read checked and failed counts on stdout and mismatch categories on stderr. |
| `review <roundId>`, `review all` or `review --all` | Measure saved rounds and flag [unusual timing or aim](#review-unusual-rounds). `all` checks completed rounds that can rank and prints only flagged ones. It changes nothing. |
| `invalidate <roundId> <reason>` | Hide that result. Keep the round, replay and first reason even if repeated. The next eligible best takes its place. |
| `invalidate <roundId> --undo` | Clear the invalidation and reason. The original result can rank again unless the player is blocked. Repeating this is safe. |
| `block <steamId> [reason]` | Store a block even before first sign-in. Repeating the command sets the supplied reason or clears it if omitted. New board reads hide that player and future sign-ins are denied. A running round finishes and is saved without a rank. Once the host sees the block, the next start returns `blocked` and closes that session. |
| `unblock <steamId>` | Clear the block and reason. Otherwise eligible results become visible again. Repeating this for an existing player is safe. |
| `forget <steamId>` | Preview only the affected player, round and replay counts. This works while the server runs. |
| `forget <steamId> --confirm` | Erase the player, block decision and every round and replay across all boards in one transaction. |
| `backup <path>` | Create and verify a new standalone SQLite file while the server runs. Relative destinations resolve from the current directory. |

Exit code `0` means success. Code `2` means bad syntax and prints usage. Code `1` means an operational failure, missing target or failed verification. Check stderr before proceeding. A replay hash detects accidental changes. Anyone who can replace both the record and hash can also defeat that check.

## Review unusual rounds

`review` helps you choose rounds to look at. **A flag is not proof of cheating.** The limits are guesses that haven't been checked against real players, and a bot with random timing and aim can pass. Never block or invalidate on a flag alone.

~~~text
round=42 steam=76561198000000001 hits=61 fastHits=0 timingSpread=3.1% centerOffset=2.4% flags=evenTiming,centeredHits
reviewed=180 flagged=1 failed=0
limits FastHitMs=100 MinFastHits=3 MinHits=10 MaxTimingSpreadPercent=10 MaxCenterOffsetPercent=10
~~~

| Flag | Raised when |
| --- | --- |
| `fastHits` | At least `MinFastHits` hits came less than `FastHitMs` after the target was first shown. |
| `evenTiming` | The time to each hit varies by less than `MaxTimingSpreadPercent` of its average. |
| `centeredHits` | Half of the hits are within `MaxCenterOffsetPercent` of the radius from the target's centre. |

The last two need at least `MinHits` hits. Set either percentage to `0` to turn that flag off.

Reviewing one round that passes verification always prints its line. `-` means the round has no hits, and `flags=none` means nothing was flagged. Limits are compared before rounding, so a flagged value can print as equal to its limit. After a network delay the measured time to a hit can be longer than what the player saw, which can hide a fast hit but never create one.

Change the limits in `Ranked:Review` in `appsettings.json`, or for one run with an environment variable such as `Ranked__Review__MinHits=20`. On the hosted server use environment variables only, because editing a release file fails its checksum. Limits are read on every run and apply to old rounds too. An invalid or misspelled limit stops `review` and nothing else.

Each round is verified first. A round that fails is reported on stderr as in `verify`, is not measured, and makes the exit code `1`. A flagged round does not.

`review all` replays every eligible round, so on a small host run it while few people are playing. The output contains Steam IDs. If you save it, run `umask 077` first and keep it in a restricted directory. Delete saved copies when you erase that player.

## Protect moderation and erasure during recovery

For the hosted board, keep a **protected off-host restore list**. Each row contains only a snapshot filename and one status, `eligible`, `suspended` or `retired`. Use one operator at a time. Replace the file atomically, make each update durable and read it back before proceeding. Keep player IDs, reasons, counts and secrets out of the list. A new or unlisted copy has no restore permission. If the list is missing, stale, incomplete, duplicated or ambiguous, **no restore is allowed**.

1. [Record service state and pause automatic starts](ranked-server-runbook.md#pause-for-moderation-or-erasure) before touching the list. Require **both** game and backup timer disabled at boot, timer stopped, backup service idle and transfers finished. A live game may continue during moderation. For erasure, preview, stop the game, confirm a clean drain and preview again.
2. Before **block, unblock, invalidate, invalidate --undo or forget --confirm**, change every eligible row to `suspended`. Require zero eligible rows before issuing the command. Keep earlier retired rows retired. Never promote an older or in-flight copy after this step.
3. Check the command outcome against the authoritative store. After interruption or reboot, keep the game offline and both units disabled. Repeat the pause checks with the original state record, re-read the list and check the actual decision. Require zero eligible rows before retrying any change. Recheck identity and preview counts before any repeated erasure. If the outcome cannot be established, stay offline. Never infer success from a lost acknowledgement.
4. Manually take a **new** post-change snapshot with the timer still disabled. Complete the [off-host transfer and rehearsal](ranked-server-runbook.md#verify-an-off-host-copy). For erasure, run the `forget` preview on the isolated restore and require `Ranked command target not found.` before removing that copy. A local success, failed copy, interrupted transfer or failed verification leaves zero eligible rows. Keep earlier copies suspended or retired. On failure investigate, confirm the current decision and retry with a fresh snapshot. If the host fails mid-change, stay offline until a safe copy can be established.
5. Retire all earlier entries permanently. For a confirmed erasure, remove all pre-erasure copies on and off the host, including intermediate files, isolated restores, quarantined stores, retained storage versions and saved `review` output that names the player. Resolve any failed removals before making recovery available. This may reduce the retained history below 14. Mark only the freshly verified ID eligible and read the list back.
6. Only after the checks above pass, [restore the recorded service state](ranked-server-runbook.md#resume-after-moderation-or-erasure).

Keep host logs restricted under their separate retention policy. Erasure deletes the player and associated records from the selected database. An older snapshot can reverse that deletion or a moderation decision even if its SQLite integrity and replay checks pass.

## Erase a player

Preview the counts, then stop the server and let all saves drain. Preview again and check the ID and counts before using the exact trailing `--confirm`. Erasure shares an exclusive maintenance lock with server startup. Leave the `.lock` file in place even after shutdown. A subsequent sign-in starts fresh and unblocked. Delete any saved [`review` output](#review-unusual-rounds) that names the player.

For a hosted erasure, start with the [restore suspension procedure](#protect-moderation-and-erasure-during-recovery) before draining. Leave the game stopped and both units disabled at boot through erasure, cleanup and recovery checks.

## Back up and rehearse a restore

1. Choose a new file in a restricted directory with no conflicting lock or journal files. For example, run `dotnet .\PrecisionArena.Server.dll admin backup 'D:\ArenaBackups\rounds-001.db'`. The command reserves `<path>.partial`, checks the copy and renames it without replacing any destination. It refuses existing files, links, journals or locks at either name.
2. Require exit `0`. SQLite online backup includes committed WAL data. The command closes and reopens the copy, validates its schema, checks integrity and foreign keys, then runs `verify all`. If the database stays busy, retry later. Treat any `.partial` left by an interruption as unverified. Choose a fresh path for a retry.
3. Record `stats` on the backup. Compare with the source at a quiet point. Live writes can change totals after the snapshot. Keep the original backup untouched.
4. Copy only the verified backup file into a separate, empty, restricted directory. Never copy just the live server's main file while WAL writes are possible. Never combine the restored file with existing `-wal`, `-shm` or `-journal` files.
5. In a separate shell, point `Ranked__DatabasePath` at the absolute path of the isolated copy. Run `admin verify all` and require zero failures. Run `admin stats` and compare all counts with the backup. Close that shell after the rehearsal.

For actual recovery, stop the server first and retain the old database and its sidecars together. On the hosted board select only an explicitly eligible snapshot and follow the [hosted recovery procedure](ranked-server-runbook.md#recover-the-hosted-board). Recovery can lose every score committed after that snapshot.
