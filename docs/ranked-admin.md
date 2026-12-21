# Ranked server administration

Run these commands on the server as the operator. They exit without starting Steam, loading the certificate or listening on any port. There is no remote administration endpoint.

## Select the database

Set `Ranked:DatabasePath` or its environment override `Ranked__DatabasePath` to the same absolute local file path for the server and every command. Create the parent directory first. Keep production data outside the publish tree so replacing the server binaries preserves the database, SQLite sidecars and maintenance lock. The [development example](../README.md#ranked-server-development) uses a disposable file.

Only normal server startup can initialize a database. It takes the exclusive maintenance lock before opening the file and holds it through shutdown. A missing setting, relative path, busy lock or failed initialization stops startup with exit code `1`. Check the path, permissions, running server and schema before retrying. The server never falls back to in-memory results. Admin commands refuse missing files and unknown schemas.

Restrict the database directory, backups and restore directories to the service account and trusted operators. They contain Steam IDs, private decisions and replays with round keys. Use a single path for each database, including its adjacent lock and SQLite files. Avoid hard links. Keep credentials and personal details out of reasons. Shell history and process listings can capture arguments.

This PowerShell example uses an existing database and runs from the publish directory.

~~~powershell
$env:Ranked__DatabasePath = 'D:\ArenaData\ranked.db'
dotnet .\PrecisionArena.Server.dll admin stats
dotnet .\PrecisionArena.Server.dll admin verify all
~~~

## Upgrade and restart

Deploy the server and game with [ranked wire v3](decisions/0004-ranked-durable-results.md) together. Older builds receive `versionMismatch` on sign-in. Allow more than 85 seconds for the default graceful stop, including the round drain and final saves. Keep the same database path on restart. Run `admin stats` and `admin verify all` to check the retained records and replays.

An official result follows a committed save. The host logs the round ID and `saveFailed` for a definite failure or `saveUnconfirmed` if it cannot determine whether the commit succeeded. Check `admin verify <roundId>` before drawing conclusions from a missing acknowledgement. The host refuses new starts while storage is unhealthy and resumes after a successful write probe or restart.

## Commands

Append one command to `PrecisionArena.Server admin`. Use the exact case shown. A Steam ID is a positive decimal integer through `18446744073709551615` with no sign, spaces or leading zeros. A round ID is a nonnegative decimal integer through `9223372036854775807`. Quote a multiword reason or path as one argument.

| Command | Effect |
| --- | --- |
| `stats` | Count players, blocks, completed and aborted rounds, invalidations and replays across all boards. `eligible` counts players with a visible best on the current board. |
| `verify <roundId>` or `verify all` | Check stored replay pairs, hashes, metadata and replayed results, including hidden rounds. `verify all` continues past mismatches. Read checked and failed counts on stdout and mismatch categories on stderr. |
| `invalidate <roundId> <reason>` | Hide that result. Keep the round, replay and first reason even if repeated. The next eligible best takes its place. |
| `block <steamId> [reason]` | Store a block even before first sign-in. Repeating the command sets the supplied reason or clears it if omitted. New board reads hide that player and future sign-ins are denied. Active sessions stay connected. Their saves are retained without a rank. |
| `unblock <steamId>` | Clear the block and reason. Otherwise eligible results become visible again. Repeating this for an existing player is safe. |
| `forget <steamId>` | Preview only the affected player, round and replay counts. This works while the server runs. |
| `forget <steamId> --confirm` | Erase the player, block decision and every round and replay across all boards in one transaction. |
| `backup <path>` | Create and verify a new standalone SQLite file while the server runs. Relative destinations resolve from the current directory. |

Exit code `0` means success. Code `2` means bad syntax and prints usage. Code `1` means an operational failure, missing target or failed verification. Check stderr before proceeding. A replay hash detects accidental changes. Anyone who can replace both the record and hash can also defeat that check.

## Erase a player

Preview the counts, then stop the server and let all saves drain. Preview again and check the ID and counts before using the exact trailing `--confirm`. Erasure shares an exclusive maintenance lock with server startup. Leave the `.lock` file in place even after shutdown. A subsequent sign-in starts fresh and unblocked.

Erasure affects the selected database. Manage host logs and prior backups under their own retention policies. Restoring an older backup can bring back erased data and older moderation decisions. Reapply required erasures and changes before resuming service.

## Back up and rehearse a restore

1. Choose a new file in a restricted directory with no conflicting lock or journal files. For example, run `dotnet .\PrecisionArena.Server.dll admin backup 'D:\ArenaBackups\rounds-001.db'`. The command refuses an existing destination, including the source or a link to it.
2. Require exit `0`. SQLite online backup includes committed WAL data. The command closes and reopens the copy, validates its schema, checks integrity and foreign keys, then runs `verify all`. If the database stays busy, retry later. Treat any file left by an interrupted backup as unverified.
3. Record `stats` on the backup. Compare with the source at a quiet point. Live writes can change totals after the snapshot. Keep the original backup untouched.
4. Copy only the verified backup file into a separate, empty, restricted directory. Never copy just the live server's main file while WAL writes are possible. Never combine the restored file with existing `-wal`, `-shm` or `-journal` files.
5. In a separate shell, point `Ranked__DatabasePath` at the absolute path of the isolated copy. Run `admin verify all` and require zero failures. Run `admin stats` and compare all counts with the backup. Close that shell after the rehearsal.

For actual recovery, stop the server first. Retain the old database and its sidecars together for rollback. Switch the service configuration to a verified restore in its own directory before restarting.
