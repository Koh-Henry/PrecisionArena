# Golden fixtures

`golden_rounds/` holds versioned replay JSON. `invalid_payloads/` (Branch 2) holds malformed Protocol payloads.

## Hand-authored, independent of the C# code

`static_zero_shots.json`, `moving_three_shots.json`, `moving_any_three_shots.json` and `chaos_three_shots.json` were
computed by the Python script below. It is a second implementation of SplitMix64, the Lemire bounded draw, the spawn
draw order per mode (cx, cy, then dir, a heading or a motion seed), the closed-form motion, Chaos stepped motion and
the round rules. It imports nothing from this repository.

- `static_zero_shots`: static preset, seed 0, no shots. 60 targets spawn at ticks 0, 121, 242, ... 7139; 59 expire.
- `moving_three_shots`: moving preset, seed 0.
  - seq 0: tick 10, hit on target 0 (spawned at 0). The shot is aimed at the computed centre at tick 10.
  - seq 1: tick 14, hit on target 1 (spawned at 11, because target 0 was hit at tick 10). Acquisition time is 3.
  - seq 2: tick 20, miss in the top-left corner (0, 24576). Target 2 spawned at tick 15.
  - Result: 2 hits, 1 miss, 59 expired, score 200, accuracy 6666, lower median 3, mean 6500.

- `moving_any_three_shots`: moving-any preset, seed 0, the same shot plan as `moving_three_shots` aimed at the computed
  2-D centre: hit at tick 10, hit on target 1 at tick 14, miss at (0, 24576) at tick 20.
- `chaos_three_shots`: chaos preset, seed 0. Hit on target 0 at tick 30, hit on target 1 (spawned at 31) at tick 200,
  miss in the top-left corner at tick 250. Result: 2 hits, 1 miss, 0 expired. Chaos targets carry `motionSeed` as a
  decimal string, and the file is replay schema 2.

Preset hashes (SHA-256 of the canonical key=value form, checked with `shasum -a 256`):

- StaticClickV1 `ec6769eac7e4aca42f568d5ad8965ac6052bc356fa66706e7fd792cbe1e4056c`
- MovingClickV1 `5f92777218e8c00094c8843123846d74515832f804d9c8c73a2fbf4405a6abc3`
- MovingAnyClickV1 `b4ffe8ee00c1b430db2dcaa34678f6456797e638e2592952d8aa538f8e192568`
- ChaosClickV1 `0ffca93207c228802b03c62b57d486d558261a3fbe248cba62b6dd851cc88cda`

Regenerate and compare (must print nothing from `git diff`):

```
awk '/^```python/{f=1;next}/^```/{f=0}f' tests/fixtures/README.md | python -I - tests/fixtures/golden_rounds
git diff --exit-code tests/fixtures/golden_rounds/static_zero_shots.json tests/fixtures/golden_rounds/moving_three_shots.json tests/fixtures/golden_rounds/moving_any_three_shots.json tests/fixtures/golden_rounds/chaos_three_shots.json
```

```python
"""Independent generator for hand-authored golden fixtures (no C# involved)."""
import hashlib
import json
import math
import re
import sys

M64 = (1 << 64) - 1
SUB = 256
W, H, HUD, PAD = 1920, 1080, 96, 16


class Rng:
    def __init__(self, seed):
        self.s = seed & M64

    def next_u64(self):
        self.s = (self.s + 0x9E3779B97F4A7C15) & M64
        z = self.s
        z = ((z ^ (z >> 30)) * 0xBF58476D1CE4E5B9) & M64
        z = ((z ^ (z >> 27)) * 0x94D049BB133111EB) & M64
        return z ^ (z >> 31)

    def next_i32(self, lo, hi):
        n = hi - lo
        t = ((1 << 32) - n) % (1 << 32) % n
        while True:
            r = self.next_u64() >> 32
            m = r * n
            if (m & 0xFFFFFFFF) >= t:
                return lo + (m >> 32)


def bounds(r):
    return ((r + PAD) * SUB, (W - r - PAD) * SUB, (HUD + r + PAD) * SUB, (H - r - PAD) * SUB)


def tdiv(a, b):
    """Division truncating toward zero, like C#. Python's // floors. b must be positive."""
    q = abs(a) // b
    return q if a >= 0 else -q


def rdiv(a, b):
    """Division rounding half away from zero (RoundDiv). b must be positive."""
    half = b // 2
    return (a + half) // b if a >= 0 else -((-a + half) // b)


def round_away(x):
    return int(math.floor(abs(x) + 0.5)) * (1 if x >= 0 else -1)


COS = [round_away(16384 * math.cos(2 * math.pi * k / 256)) for k in range(256)]


def scaled(m, h):
    """The vector of magnitude m along heading h (256 headings), components rounded half away from zero."""
    return rdiv(m * COS[h & 255], 16384), rdiv(m * COS[(h + 192) & 255], 16384)


def ceil_sqrt(v):
    r = math.isqrt(v)
    return r if r * r == v else r + 1


SPEED_MIN, SPEED_MAX, ACCEL = 32768, 393216, 10923  # Q8 units per tick
TIMER_MIN, TIMER_MAX, SNAP_ONE_IN = 18, 60, 3


class Chaos:
    """Port of ChaosMotion. Positions and velocities are Q8; the order of draws and arithmetic is binding."""

    def __init__(self, t, r):
        self.rng = Rng(t["motionSeed"])
        lo, hi, ylo, yhi = bounds(r["targetRadius"])
        self.lim = [(lo << 8, hi << 8), (ylo << 8, yhi << 8)]
        self.p = [t["cx"] << 8, t["cy"] << 8]
        self.v = list(self.draw())
        self.d = list(self.draw())
        self.timer = self.rng.next_i32(TIMER_MIN, TIMER_MAX + 1)

    def draw(self):
        h = self.rng.next_i32(0, 256)  # heading before speed
        s = self.rng.next_i32(SPEED_MIN, SPEED_MAX + 1)
        return scaled(s, h)

    def step(self):
        self.timer -= 1
        if self.timer == 0:
            self.d = list(self.draw())
            self.timer = self.rng.next_i32(TIMER_MIN, TIMER_MAX + 1)
            if self.rng.next_i32(0, SNAP_ONE_IN) == 0:
                self.v = list(self.d)
        e = [self.d[0] - self.v[0], self.d[1] - self.v[1]]
        e2 = e[0] * e[0] + e[1] * e[1]
        if e2 > ACCEL * ACCEL:
            n = ceil_sqrt(e2)
            e = [tdiv(e[0] * ACCEL, n), tdiv(e[1] * ACCEL, n)]
        self.v = [self.v[0] + e[0], self.v[1] + e[1]]
        s2 = self.v[0] * self.v[0] + self.v[1] * self.v[1]
        if s2 > SPEED_MAX * SPEED_MAX:
            n = ceil_sqrt(s2)
            self.v = [tdiv(self.v[0] * SPEED_MAX, n), tdiv(self.v[1] * SPEED_MAX, n)]
        for a in (0, 1):
            lo, hi = self.lim[a]
            p = self.p[a] + self.v[a]
            if p < lo:
                p, self.v[a], self.d[a] = 2 * lo - p, abs(self.v[a]), abs(self.d[a])
            elif p > hi:
                p, self.v[a], self.d[a] = 2 * hi - p, -abs(self.v[a]), -abs(self.d[a])
            self.p[a] = p

    def center(self):
        return self.p[0] >> 8, self.p[1] >> 8


RULES = {
    "static": dict(rulesetVersion=1, mode="static", tickRate=120, durationTicks=7200,
                   targetRadius=32, lifetimeTicks=120, moveSpeed=0),
    "moving": dict(rulesetVersion=1, mode="moving", tickRate=120, durationTicks=7200,
                   targetRadius=32, lifetimeTicks=120, moveSpeed=240),
    "moving_any": dict(rulesetVersion=1, mode="movingAny", tickRate=120, durationTicks=7200,
                       targetRadius=32, lifetimeTicks=120, moveSpeed=240),
    "chaos": dict(rulesetVersion=1, mode="chaos", tickRate=120, durationTicks=7200,
                  targetRadius=32, lifetimeTicks=7200, moveSpeed=720),
}
MODE_INT = {"static": 0, "moving": 1, "movingAny": 2, "chaos": 3}


def rules_hash(r):
    keys = ["rulesetVersion", "mode", "tickRate", "durationTicks", "targetRadius", "lifetimeTicks", "moveSpeed"]
    text = "".join(f"{k}={MODE_INT[r[k]] if k == 'mode' else r[k]}\n" for k in keys)
    return hashlib.sha256(text.encode("utf-8")).hexdigest(), text


def reflect(start, v, elapsed, lo, hi):
    S = hi - lo
    P = 2 * S
    u = (start - lo) + v * elapsed
    m = ((u % P) + P) % P
    return lo + (m if m <= S else P - m)


def center_x(t, r, tick):
    if r["mode"] == "static":
        return t["cx"]
    lo, hi, _, _ = bounds(r["targetRadius"])
    v = r["moveSpeed"] * SUB // r["tickRate"]
    return reflect(t["cx"], t["dir"] * v, tick - t["spawnTick"], lo, hi)


def closed_center(t, r, tick):
    """Centre of a Static, Moving or MovingAny target (Chaos has no closed form)."""
    if r["mode"] != "movingAny":
        return center_x(t, r, tick), t["cy"]
    lo, hi, ylo, yhi = bounds(r["targetRadius"])
    vx, vy = scaled(r["moveSpeed"] * SUB // r["tickRate"], t["dir"])
    e = tick - t["spawnTick"]
    return reflect(t["cx"], vx, e, lo, hi), reflect(t["cy"], vy, e, ylo, yhi)


class Sim:
    def __init__(self, r, seed):
        self.r, self.rng = r, Rng(seed)
        self.b = bounds(r["targetRadius"])
        self.targets, self.decisions = [], []
        self.hits = self.misses = self.expired = self.rejected = 0
        self.acq = []
        self.active = None
        self.chaos = None
        self.sched = None
        self.cur = 0
        self.last_seq = -1
        self.last_shot_tick = -1
        self.done = False
        self.spawn(0)

    def spawn(self, tick):
        lo, hi, ylo, yhi = self.b
        cx = self.rng.next_i32(lo, hi + 1)
        cy = self.rng.next_i32(ylo, yhi + 1)
        mode = self.r["mode"]
        t = dict(id=len(self.targets), spawnTick=tick, cx=cx, cy=cy)
        if mode == "movingAny":
            t["dir"] = self.rng.next_i32(0, 256)
        elif mode == "chaos":
            t["dir"] = 0
            t["motionSeed"] = str(self.rng.next_u64())
        else:
            t["dir"] = -1 if self.rng.next_i32(0, 2) == 0 else 1
        self.targets.append(t)
        self.active, self.sched = t, None
        self.chaos = Chaos(dict(t, motionSeed=int(t["motionSeed"])), self.r) if mode == "chaos" else None

    def center(self):
        """Centre of the active target at the current tick."""
        if self.chaos:
            return self.chaos.center()
        return closed_center(self.active, self.r, self.cur)

    def advance(self, tick):
        for b in range(self.cur + 1, tick + 1):
            if self.done:
                return
            if b >= self.r["durationTicks"]:
                self.done = True
                self.cur = self.r["durationTicks"]
                return
            if self.active and b >= self.active["spawnTick"] + self.r["lifetimeTicks"]:
                self.expired += 1
                self.active, self.chaos, self.sched = None, None, b + 1
            if self.active and self.chaos and self.active["spawnTick"] < b:
                self.chaos.step()
            if self.sched == b:
                self.spawn(b)
            self.cur = b

    def submit(self, seq, tick, x, y):
        assert not self.done and seq > self.last_seq and tick >= self.cur
        self.last_seq = seq
        self.advance(tick)
        assert tick == self.cur and tick != self.last_shot_tick
        lo, hi, ylo, yhi = self.b
        assert 0 <= x < W * SUB and HUD * SUB <= y < H * SUB
        a = self.active
        d = dict(sequence=seq, tick=tick, x=x, y=y)
        if a:
            ax, ay = self.center()
        if a and (x - ax) ** 2 + (y - ay) ** 2 <= (self.r["targetRadius"] * SUB) ** 2:
            self.hits += 1
            self.acq.append(tick - a["spawnTick"])
            self.active, self.chaos, self.sched = None, None, tick + 1
            d.update(status="hit", reason=None, targetId=a["id"])
        else:
            self.misses += 1
            d.update(status="miss", reason=None, targetId=None)
        self.last_shot_tick = tick
        self.decisions.append(d)

    def record(self, seed, abort=None):
        res = dict(hits=self.hits, misses=self.misses, expired=self.expired, rejected=self.rejected,
                   score=100 * self.hits)
        n = self.hits + self.misses
        res["accuracyBasisPoints"] = 0 if n == 0 else self.hits * 10000 // n
        s = sorted(self.acq)
        res["medianAcquisitionTicks"] = s[(len(s) - 1) // 2] if s else None
        res["meanAcquisitionTicksX1000"] = sum(s) * 1000 // len(s) if s else None
        h, _ = rules_hash(self.r)
        schema = 1 if self.r["mode"] in ("static", "moving") else 2
        return dict(replaySchemaVersion=schema, rulesetVersion=1, simulationVersion=1, generatorVersion=1,
                    arithmeticVersion=1, rulesetHash=h, ruleset=self.r,
                    seed=None if seed is None else str(seed), targets=self.targets, shots=self.decisions,
                    terminal=dict(state="completed", abortReason=None, tick=self.r["durationTicks"]),
                    result=res)


def write(path, rec):
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        text = json.dumps(rec, indent=2)
        # One line per target / shot keeps the fixture reviewable.
        text = re.sub(r'\{\n\s+("id"|"sequence").*?\n\s+\}',
                      lambda m: re.sub(r"\s*\n\s*", " ", m.group(0)), text, flags=re.S)
        f.write(text + "\n")


def main(out):
    # static_zero_shots: seed 0, no shots.
    s = Sim(RULES["static"], 0)
    s.advance(7200)
    write(f"{out}/static_zero_shots.json", s.record(0))

    # moving_three_shots: seed 0, hit t0 @10 (aimed at computed centre), hit t1 @14 (spawned @11), miss @20 (corner).
    m = Sim(RULES["moving"], 0)
    m.advance(10)
    t0 = m.targets[0]
    m.submit(0, 10, center_x(t0, m.r, 10), t0["cy"])
    m.advance(14)
    t1 = m.targets[1]
    assert t1["spawnTick"] == 11
    m.submit(1, 14, center_x(t1, m.r, 14), t1["cy"])
    m.submit(2, 20, 0, HUD * SUB)  # top-left corner, always outside any target
    m.advance(7200)
    write(f"{out}/moving_three_shots.json", m.record(0))

    # moving_any_three_shots: seed 0, same shot plan as moving_three_shots, aimed at the computed 2-D centre.
    a = Sim(RULES["moving_any"], 0)
    a.advance(10)
    a.submit(0, 10, *a.center())
    a.advance(14)
    assert a.targets[1]["spawnTick"] == 11
    a.submit(1, 14, *a.center())
    a.submit(2, 20, 0, HUD * SUB)
    a.advance(7200)
    write(f"{out}/moving_any_three_shots.json", a.record(0))

    # chaos_three_shots: seed 0, hit t0 @30, hit t1 @200 (spawned @31), miss @250 in the corner.
    c = Sim(RULES["chaos"], 0)
    c.advance(30)
    c.submit(0, 30, *c.center())
    c.advance(200)
    assert c.targets[1]["spawnTick"] == 31
    c.submit(1, 200, *c.center())
    c.submit(2, 250, 0, HUD * SUB)
    c.advance(7200)
    assert (c.hits, c.misses, c.expired) == (2, 1, 0)
    write(f"{out}/chaos_three_shots.json", c.record(0))
    for k in ("static", "moving", "moving_any", "chaos"):
        print(k, rules_hash(RULES[k])[0])


main(sys.argv[1])
```

## Generated

`static_all_miss`, `static_mixed`, `moving_mixed`, `moving_wall_reflection`, `aborted_restart`,
`moving_any_mixed`, `chaos_mixed` and `event_based_static` are written by `FixtureWriter` (tests/Simulation.Tests) only when `PA_WRITE_FIXTURES=1`:

```
PA_WRITE_FIXTURES=1 dotnet test tests/Simulation.Tests --filter FullyQualifiedName~FixtureWriter
```

Commit them and review the diff. CI never sets the variable; the replay tests fail when a fixture is missing.

`ranked_rounds/completed_with_charges` and `ranked_rounds/aborted_in_countdown` are ranked round records (the replay and its envelope), written the same way by `RankedFixtureWriter` (tests/Ranked.Tests, `--filter FullyQualifiedName~RankedFixtureWriter`); `GoldenRankedTests` audits each one and checks that it re-serializes byte for byte.

## Must fail

`unsupported_schema.json` has `replaySchemaVersion: 99` and must throw `UnsupportedReplayException`.
