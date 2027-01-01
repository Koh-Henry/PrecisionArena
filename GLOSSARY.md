# Precision Arena

A Windows aim-training game. Phase 1 is a local practice slice: the player clicks circular targets in timed rounds and gets deterministic, replayable results, with foundations for later ranked play and protection research.

## Language

### Play

**Local Practice**:
The only kind of play in Phase 1: offline, fully client-controlled and explicitly unverified. Its results can never become ranked results.
_Avoid_: Verified, official, ranked (for any Phase 1 result)

**Ranked**:
Server-owned play (workstream P2), not part of Phase 1: the player signs in with Steam, plays Chaos v1 rounds that the server runs, judges and stores, and sees Top 100 and Friends standings from the **Board**. A round runs over the **Round channel**, or over WSS when the channel can't be bound.
_Avoid_: Competitive, online (as synonyms for ranked)

**Mode**:
The kind of target behaviour in a round: Static Click, Moving Click, Moving: any direction or Chaos.
_Avoid_: Game type, level

**Static Click**:
The mode where each target stays still for its lifetime.

**Moving Click**:
The mode where each target moves horizontally at constant speed and reflects off the edges of its legal area.

**Moving: any direction**:
The mode where each target moves in a straight line at constant speed, on a heading drawn when it spawns, and reflects off the edges of its legal area.

**Chaos**:
The mode where the target stays until it is hit, keeps changing its speed and direction, and reflects off the edges of its legal area. It is the mode ranked rounds use.

**Session**:
The player's ongoing practice context that starts rounds, accepts shots and reports state, results and errors. One session runs many rounds.
_Avoid_: Game, match

**Round**:
One timed attempt in a session: a countdown followed by a fixed run of ticks, ending as completed or aborted.
_Avoid_: Game, match, run, attempt

**Countdown**:
The 3-second lead-in before a round's first tick. It is outside scoring, and stopping during it produces no result.

**Completed**:
A round that ran to its full duration.

**Aborted**:
A round ended early for a recorded reason, such as restart, menu, focus loss, timing discontinuity, queue overflow or failure.
_Avoid_: Cancelled, failed (failure is one abort reason)

**Timing discontinuity**:
An abort reason meaning the game fell too far behind real time to keep the round honest, so it stopped the round rather than stretching or skipping time.
_Avoid_: Lag, freeze

### Time and space

**Tick**:
The indivisible unit of round time: 120 per second in rules v1. All gameplay outcomes are decided at ticks, never at frames.
_Avoid_: Frame, step

**Arena**:
The fixed 1920×1080 logical field the round takes place in, including the HUD band at the top.
_Avoid_: Screen, window, viewport

**Logical unit**:
One unit of arena distance. The arena is 1920×1080 logical units regardless of window size.
_Avoid_: Pixel

**Subunit**:
1/256 of a logical unit: the integer resolution at which positions and hits are decided.

**Playable rectangle**:
The part of the arena below the HUD band where shots count and targets appear.
_Avoid_: Play area, field

**HUD band**:
The top strip of the arena reserved for the HUD. Clicks there never become shots.

### Targets

**Target**:
The single circular thing the player tries to hit. At most one is active at a time.

**Active target**:
The target that can currently be hit: spawned, not yet hit and not yet expired.

**Spawn**:
A target's appearance at a given tick and position. The first target spawns at tick 0.

**Lifetime**:
How many ticks a target stays active if nobody hits it.

**Expiry**:
A target reaching the end of its lifetime unhit. It counts as expired, with no score penalty and no implied miss.
_Avoid_: Timeout, miss (for an expiry)

**Gap tick**:
The one tick after a hit or expiry when no target is active. The replacement spawns on the next tick, and a shot during the gap is a miss.

### Shots and outcomes

**Shot**:
One left-button press inside the playable rectangle during a running round, submitted for a decision.
_Avoid_: Click (for the submitted shot; "click" is the raw input)

**Sequence**:
A shot's position in the round's order of submitted shots. Each sequence number can be used only once.

**Decision**:
The outcome for one shot: hit, miss or rejected, at a specific tick, with a reason when rejected.
_Avoid_: Result (reserve "result" for the whole round)

**Hit**:
A decision where the shot's point lies inside or exactly on the active target's circle at the decision tick.

**Miss**:
A decision for a valid shot that didn't hit an active target, including a shot during a gap tick.

**Rejected**:
A decision for a shot that wasn't allowed to count, for example a second shot in the same tick, a shot out of bounds or a shot after the round ended. It never affects score or accuracy.
_Avoid_: Invalid, ignored (ignored input never becomes a shot at all)

**Result**:
The final statistics of a round: terminal state, hits, misses, expired, rejected, score, accuracy and acquisition times.
_Avoid_: Score (score is one field of the result)

**Score**:
100 points per hit in rules v1. There is no speed bonus or miss penalty.

**Accuracy**:
Hits as a share of hits plus misses. Rejected shots and expiries don't count.

**Acquisition time**:
Ticks from a target's spawn to the hit on it, reported as a median and a mean per round. It is simulation-relative, not measured human reaction time.
_Avoid_: Reaction time

**Personal best**:
The best completed round for one configuration: highest score, then fewest misses, with the earlier round winning a full tie.
_Avoid_: High score, record

**Configuration**:
The mode, rules hash and input category that a personal best is keyed on. Rounds with different configurations never share a best.

### Rules and identity

**Ruleset**:
The frozen set of outcome-affecting values for a round: mode, tick rate, duration, target radius, lifetime and move speed.
_Avoid_: Settings, config (settings are player preferences)

**Preset**:
One of the four built-in rulesets: Static Click v1, Moving Click v1, Moving: any direction v1 or Chaos v1.

**Custom practice**:
A ruleset derived from a preset with a player-chosen target radius or lifetime; Chaos changes only the radius. It has its own rules hash and its own personal bests.

**Rules hash**:
The identifier of a ruleset's exact values. It identifies a configuration and gives no tamper resistance.
_Avoid_: Checksum, signature

**Rules version**:
The version of the rule definitions themselves. Changing an outcome-affecting rule means a new version, not a silent rewrite of old results.

**Input category**:
The kind of input device a round was played with. In Phase 1 it is always mouse.

**Seed**:
The starting value that determines a round's target spawns. A practice seed never appears in session snapshots, and a ranked seed would never ship in the client.

**Round ID**:
The random identifier of one round, unique across launches.

**Settings**:
The player's saved preferences: default mode, custom radius and lifetime, sensitivity, cursor look, size and trail, fullscreen, volume and whether to save replays.
_Avoid_: Ruleset, options

**History**:
The local list of past round summaries that personal bests are derived from. It is editable by the player and so is untrusted.

### Ranked play

**Ranked round**:
A round the server runs and judges: the server owns the clock, the targets and every decision. It has 7200 ticks of round time, ending as completed or aborted.
_Avoid_: Online round

**Round channel**:
The DTLS-encrypted UDP path a ranked round's messages take once it is bound. Every message is repeated until it is acknowledged. WSS carries the round when the channel can't be bound.
_Avoid_: UDP mode, fast path

**Round time**:
Time counted in a ranked round: ticks during which a target is on the player's screen. Compare wall time, which also includes the uncounted gaps.
_Avoid_: Game time

**Target clock**:
A target's own tick count, which reads 0 when it reaches the player's screen. Shots name the target and the tick on its clock.

**Compensation window**:
How old a shot may be and still cost no round time: the measured round trip plus the render margin and a jitter tolerance, up to the Cap. Written W.
_Avoid_: Lag allowance

**Start tick**:
The tick a target's clock starts at when its predecessor's hit was older than the compensation window. It is the charge: those ticks count as round time.
_Avoid_: Penalty

**Uncounted gap**:
The wall time from a hit until the next target reaches the player's screen. Round time skips it. It is not the **Gap tick**, which is one tick of round time with no active target.

**Board**:
The leaderboard for ranked Chaos v1, identified by a board id. There is one board and no seasons. A change to the rules hash, the ranked generator version or the timing rules version starts a new board, and old boards stay stored but aren't shown. An unblocked player's entry is their highest eligible score, then fewest misses. A full tie goes to the round stored first. Every round records its board id.
_Avoid_: Season, ladder

**Round key**:
The 256-bit secret the server draws for each ranked round. Target positions and motion come from it, and it is never sent.

**Official result**:
The result the server computes from its own judged shots and stores for a ranked round. Nothing the game claims becomes part of it.
_Avoid_: Verified result (as a synonym)

**Block list**:
The Steam IDs the ranked server refuses to sign in. The server checks it after Steam accepts a ticket, and a listed player gets `blocked`. The owner changes the list in the ranked database with local admin commands. A new block hides the player from the board immediately. After the server refreshes the list, it also refuses their next round start.
_Avoid_: Ban list

**Invalidated round**:
A stored round the owner has excluded from the board. Its replay is kept. Undoing the decision restores eligibility under the original tie order.

**Round review**:
A local admin command that measures stored rounds and flags unusual timing or aim. A flag is a reason to look at a round. It never changes a round or a player.
_Avoid_: Cheat detection

**Visible time**:
Ticks from the first tick of a ranked target that was shown to the hit on it. Unlike **Acquisition time**, it leaves out ticks skipped after a late shot.
_Avoid_: Reaction time

### Replay and verification

**Replay**:
A versioned record of a round, holding the ruleset, seed or target events, every decision and the expected result. Running it reproduces the round.
_Avoid_: Recording, demo

**Seed-based replay**:
A replay that regenerates targets from its seed, which checks target generation as well as scoring.

**Event-based replay**:
A replay that carries its recorded target spawns and has no seed, so it checks scoring only.

**Self-check**:
Replaying every terminal round immediately against its own replay. A mismatch is evidence of a session bug, not a player fault.

**Golden fixture**:
A committed reference replay that must reproduce with zero mismatches on every supported platform.

**Mismatch**:
One difference between what a replay recorded and what replaying it produced.

### Builds and research

**Export**:
A packaged Windows build of the game, either debug or release, produced outside the editor.
_Avoid_: Build (on its own, "build" is ambiguous with compiling)

**Clean machine**:
A Windows environment with no editor, SDK or .NET runtime installed, used to prove an export runs on its own.

**Protection status**:
The state reported by the protection seam. In Phase 1 it is always unprotected, and it is never evidence of trust.

**Diagnostics**:
Opt-in, local-only timing and input measurements recorded for a round. They never affect scoring.
_Avoid_: Telemetry (nothing is uploaded)

**Input evidence**:
Raw input samples (motion, press, release) captured for diagnostics and future anti-cheat research. They are separate from replay truth.

### Planning

**Workstream**:
One of the roadmap's tracks P0–P6: foundation, playable slice, ranked foundation, protection research, client anti-cheat, detection and review, and validation and release.
_Avoid_: Phase (Phase 1 spans P0 and P1)

**Piece**:
One spec-and-plan unit of Phase 1: A (M1–M3), B (M4–M5) or C (M6–M7).

**Milestone**:
A numbered Phase 1 step, M0–M7, usually delivered as one reviewed pull request.
