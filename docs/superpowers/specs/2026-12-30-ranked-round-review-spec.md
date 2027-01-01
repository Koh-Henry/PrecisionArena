# Ranked round review spec

2026-12-30 · PrecisionArena · Status: approved

## Problem and goal

The ranked server saves every round with a replay, but nothing helps the owner find rounds worth a closer look. Workstream P5 (detection and review) starts with "explainable rules and statistical baselines" ([plan §8](../../../Precision_Arena_Development_Plan_v0.1.md)), and no part of it exists yet.

Add one local, read-only admin command, `admin review`. It measures saved ranked rounds and names the unusual ones, with the reason and the numbers behind it.

## Non-goals

- Any automatic action. Review never blocks a player, invalidates a round or changes the database. The plan rules out automatic bans from uncalibrated heuristics.
- Cursor paths. A replay holds shots, not the movement between them.
- Comparing a player's rounds with each other, trained models, a dashboard or replay viewer, and a remote endpoint.
- Changing limits from the game or over the network, limits per player, and custom rules. Only the five limits below are settings.
- Client, protocol, database schema and protection work. Henry's `feature/r1-spikes` covers protection.

## Users and flows

The operator runs the command on the server, as with `admin verify`. The server can be running or stopped.

| Flow | Result |
|---|---|
| `admin review all` | One line per flagged round, then the totals and limits lines. Exit `0`. |
| `admin review <roundId>` | That round's line, flagged or not and in any state, then the totals and limits lines. Exit `0`. |
| Nothing to review | Totals and limits only, with `reviewed=0`. Exit `0`. |
| Stored round fails its audit, or the ID is missing | `round=<id> mismatches=<categories>` on stderr, as `verify` prints it. The round is not measured, the rest continue, `failed` counts it. Exit `1`. |
| Bad syntax | Usage on stderr before the database is opened. Exit `2`. |
| A review setting is misspelled, not a number or out of range | `Review settings are invalid. Check Ranked:Review.` on stderr before the database is opened. Exit `1`. Other admin commands and the server ignore these settings and still work. |
| Missing file or unknown schema | The existing generic message, with no path or exception text. Exit `1`. |

A flag is not a failure, so flagged rounds still exit `0`.

## Interface

```text
PrecisionArena.Server admin review <roundId|all|--all>

round=42 steam=76561198000000001 hits=61 fastHits=0 timingSpread=3.1% centerOffset=2.4% flags=evenTiming,centeredHits
reviewed=180 flagged=1 failed=0
limits FastHitMs=100 MinFastHits=3 MinHits=10 MaxTimingSpreadPercent=10 MaxCenterOffsetPercent=10
```

`flags=none` marks an unflagged single round. `timingSpread` and `centerOffset` print `-` when the round has no hits. Measurements use the invariant culture with one decimal. The last line always shows the limits in force, so saved output explains its own flags.

## Design

**What gets reviewed.** `all` covers rounds that can rank: completed, not invalidated, on the current board, by a player who isn't blocked. These are the conditions the leaderboard query uses, but review covers every such round, not only each player's best. A single ID accepts any stored round on the current rules, including aborted and invalidated ones.

**Audit first.** Each round passes the existing `StoredAudit.Check` before it is measured, so a damaged or altered record never produces a review result.

**Measurements.** Only hits are measured.

| Name | Meaning |
|---|---|
| Visible time | Ticks from the target's first shown tick to the hit: `shot.Tick - target.SpawnTick - envelopeTarget.StartTick`. |
| `fastHits` | Hits with a visible time under `FastHitMs`. At 120 ticks per second, the default 100 ms is 12 ticks. |
| `timingSpread` | Population standard deviation of visible time as a percentage of its mean. It is `0` for a single hit, and when every visible time is 0 ticks. The normal rule then applies. |
| `centerOffset` | Median distance from the target's centre at the shot's tick, as a percentage of its radius. The centre comes from stepping the target's motion `shot.Tick - target.SpawnTick` times, including ticks the player never saw. The lower median, as in the round result. |

Acquisition time can't be used here. When a shot arrives later than the allowed window, the server starts the next target `StartTick` ticks into its life. Acquisition time counts those ticks, but the player never saw them.

**Flags, with the default limits.**

| Flag | Condition | Why |
|---|---|---|
| `fastHits` | 3 or more fast hits | 100 ms is the usual floor for a human reaction, before any mouse movement. One or two can be luck. |
| `evenTiming` | 10 or more hits and `timingSpread` below 10% | Targets appear at random distances, so human times vary widely. |
| `centeredHits` | 10 or more hits and `centerOffset` below 10% | Half of all hits land within 3.2 units of a moving centre. |

These limits are starting guesses. No consented human rounds exist to calibrate them, so the guide must call a flag a reason to look, never proof. A bot with random delay and random aim passes all three.

**Settings.** The limits live in the server's existing configuration, in a new `Ranked:Review` section of `appsettings.json`.

| Setting | Default | Allowed | Effect |
|---|---|---|---|
| `FastHitMs` | 100 | 1–60000 | A hit sooner than this counts as fast. |
| `MinFastHits` | 3 | 1 or more | Fast hits needed to raise `fastHits`. |
| `MinHits` | 10 | 1 or more | Hits needed before `evenTiming` or `centeredHits` can be raised. |
| `MaxTimingSpreadPercent` | 10 | 0–100 | `evenTiming` is raised below this. `0` turns it off. |
| `MaxCenterOffsetPercent` | 10 | 0–100 | `centeredHits` is raised below this. `0` turns it off. |

An environment variable overrides the file, as for every other setting. For one stricter run:

```bash
Ranked__Review__MaxTimingSpreadPercent=15 ./PrecisionArena.Server admin review all
```

On the hosted server, use environment variables only. Its release files are checksummed, so editing `appsettings.json` there would fail the release check. Each run reads the settings again, so nothing needs a restart, and a change applies to old rounds too.

**Rejected:** command-line options for the limits (a second way to set the same values), SQL-only rules (`median_ticks` includes unseen ticks and there is no aim data), and saving review results in the database (needs a schema change, and results can be recomputed at any time).

## Units

| Unit | Purpose | Depends on |
|---|---|---|
| `RoundReview` in `PrecisionArena.Ranked/Review` | Pure: `Measure(RankedRoundRecord, ReviewLimits) → ReviewReport`. Assumes an audited record. `ReviewLimits` holds the five values and their defaults. | Simulation (`ChaosMotion`) |
| `AdminReview` in `PrecisionArena.Server/Storage` | Reads and checks the limits, selects rounds, audits, measures and prints. | `RankedDatabase`, `StoredAudit`, `RoundReview` |
| `StoredAudit.Check` overload | Also returns the unpacked record, so review doesn't unpack it twice. | Existing code |
| `AdminCommand` | Two new cases, the usage text and an optional configuration section, so existing callers don't change. | `AdminReview` |
| `Program` | Passes `Ranked:Review` to the admin command. | Existing configuration |

## Data and API

No schema, protocol or package change. The command opens the database read-only. As in `verify all`, the ID reader stays open so every round comes from one snapshot. Work grows linearly with the number of rounds, and records are held one at a time. Lines are printed after the database closes, so a pager that stops reading can't hold the snapshot open.

## Security

- Access is unchanged: local operator access to the database file. There is no network endpoint.
- Arguments are parsed before the database is opened, with the existing `TryRoundId`. SQL values are parameters.
- Output includes the Steam ID, which `block` needs. It never includes the round key, build claims, reasons or paths.
- Saved output is personal data. The guide tells the operator to delete it when erasing that player.

## Testing

Everything runs on Linux with `dotnet test`.

| Case | Where |
|---|---|
| Varied human-like round has no flags | `Ranked.Tests` |
| Each flag alone, from a round that trips only that rule | `Ranked.Tests` |
| Limits: 2 and 3 fast hits, 11 and 12 visible ticks, 9 and 10 hits, offsets of 3 and 4 units | `Ranked.Tests` |
| A late-start target uses visible time | `Ranked.Tests` |
| Each limit changes the outcome of the same round, and `0` turns a percentage rule off | `Ranked.Tests` |
| Misspelled, non-numeric and out-of-range settings are refused, and `stats` still works with them | `Server.Tests` |
| Shipped `appsettings.json` holds every limit at its default | `Server.Tests` |
| One hit, and hits at zero visible ticks, give a spread of `0` | `Ranked.Tests` |
| No hits gives no measurements and no flags | `Ranked.Tests` |
| `all` prints only flagged rounds and skips aborted, invalidated, blocked and old-board ones | `Server.Tests` |
| A single ID prints an unflagged or aborted round | `Server.Tests` |
| Altered and missing rounds are reported, not measured, and exit `1` | `Server.Tests` |
| Bad syntax prints usage without opening the database | `Server.Tests` |
| The built server program runs `admin review all` and obeys an environment override | `Server.Tests`, as a child process |

Done means both test projects pass and the last case shows the command is wired to the real program. An earlier admin command was tested but never connected.

## Decisions

| Question | Choice | Why |
|---|---|---|
| Which rounds does `all` check? | Rounds that can rank | Others never reach the board and add noise. |
| What does `all` print? | Flagged rounds only | Short output. A single ID always shows its numbers. |
| Can the limits be changed? | Yes, in the server settings | Kevin asked for it. They are guesses that need tuning. |
| Show the Steam ID? | Yes | It links rounds by one player and `block` needs it. |

## Assumptions

- Blocked players' rounds can't rank, so `all` skips them.
- Rounds on older boards are out of scope: the audit accepts only the current rules.
- `review --all` is accepted because `verify --all` is.
- This ships as one pull request. Neither the code nor the test helpers overlap with files changed on `feature/r1-spikes`, except `GLOSSARY.md`, where the edits are in different sections.

## Open questions

None.
