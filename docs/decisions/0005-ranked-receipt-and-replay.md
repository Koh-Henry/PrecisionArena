# ADR-0005. Ranked receipt time and replay evidence

Accepted 2027-01-01. Supersedes the stored record format in [ADR-0004](0004-ranked-durable-results.md).

## Decision

Use the host's first receipt of a shot to calculate age, as specified by the [Ranked rules](../superpowers/specs/2026-11-27-ranked-foundation-design.md). The scheduler can advance between receipt and in-order delivery. Substituting the later clock can add a charge to a hit or reject it as late. A receipt before the first spawn is a countdown shot.

Feed progression, spawning and settlement use the monotonic round clock. A hit starts the next target when the host handles it. A completed round stays final. When a shot is handed over, the host advances the round to the processing time before judging the claim. Reaching the deadline closes the round even if a buffered shot was received earlier. The round freezes its deadline once per target on entering the end wait. Later RTT samples can affect shot compensation but cannot move that deadline.

New rounds use **envelope format 3**. Wire v3, the inner simulation replay, timing rules v1, generator, board identity and SQLite schema stay unchanged. Existing rankings and stored bytes are retained.

| Evidence | Verification |
| --- | --- |
| Shot arrival and optional handling time | Arrival determines age. Omitted handling time means immediate processing. Handling stays in order and determines the next spawn. |
| Target spawn, start tick and round tick | The first target waits for countdown. Each later target follows its hit and starts with the recorded charge. |
| Ping send, receive and counts | Replies follow sends and precede the decisions using them. Initial samples can precede the round. |
| Target end wait | The recorded entry time and sample count freeze the deadline. A shot at that deadline is too late. Completion needs the elapsed wait or a hit on the last tick. |
| End state, reason and time | State and reason must agree with simulation. A countdown abort may have no spawned target. |
| Format 2 | Check whether a recorded ping prefix permits the shot or completion. The old writer could take a scheduler timestamp before processing a concurrent pong. Arrival time and the exact frozen sample count cannot be recovered. |

## Deployment and recovery

Stop and drain the host, verify a backup, and install readers that support both formats before enabling the new writer. Keep the matching admin binary for verification and restore. Older readers reject format 3. For rollback after new rounds have been saved, keep the dual-format reader or preserve the new database separately and restore the verified pre-upgrade backup into a separate directory. Restoring that snapshot excludes subsequent results. Never rewrite old scores or strip evidence from saved records.
