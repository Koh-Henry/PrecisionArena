# Golden fixtures

`golden_rounds/` holds versioned replay JSON. `invalid_payloads/` (Branch 2) holds malformed Protocol payloads.

## Hand-authored, independent of the C# code

`static_zero_shots.json` and `moving_three_shots.json` were computed by the Python script below. It is a second
implementation of SplitMix64, the Lemire bounded draw, the spawn draw order (cx, cy, dir), the closed-form motion
and the round rules. It imports nothing from this repository.

- `static_zero_shots`: static preset, seed 0, no shots. 60 targets spawn at ticks 0, 121, 242, ... 7139; 59 expire.
- `moving_three_shots`: moving preset, seed 0.
  - seq 0: tick 10, hit on target 0 (spawned at 0). The shot is aimed at the computed centre at tick 10.
  - seq 1: tick 14, hit on target 1 (spawned at 11, because target 0 was hit at tick 10). Acquisition time is 3.
  - seq 2: tick 20, miss in the top-left corner (0, 24576). Target 2 spawned at tick 15.
  - Result: 2 hits, 1 miss, 59 expired, score 200, accuracy 6666, lower median 3, mean 6500.

Preset hashes (SHA-256 of the canonical key=value form, checked with `shasum -a 256`):

- StaticClickV1 `ec6769eac7e4aca42f568d5ad8965ac6052bc356fa66706e7fd792cbe1e4056c`
- MovingClickV1 `5f92777218e8c00094c8843123846d74515832f804d9c8c73a2fbf4405a6abc3`

Regenerate and compare (must print nothing from `git diff`):

```
awk '/^```python/{f=1;next}/^```/{f=0}f' tests/fixtures/README.md | python3 -I - tests/fixtures/golden_rounds
git diff --exit-code tests/fixtures/golden_rounds/static_zero_shots.json tests/fixtures/golden_rounds/moving_three_shots.json
```

```python
"""Independent generator for hand-authored golden fixtures (no C# involved)."""
import hashlib
import json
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


RULES = {
    "static": dict(rulesetVersion=1, mode="static", tickRate=120, durationTicks=7200,
                   targetRadius=32, lifetimeTicks=120, moveSpeed=0),
    "moving": dict(rulesetVersion=1, mode="moving", tickRate=120, durationTicks=7200,
                   targetRadius=32, lifetimeTicks=120, moveSpeed=240),
}
MODE_INT = {"static": 0, "moving": 1}


def rules_hash(r):
    keys = ["rulesetVersion", "mode", "tickRate", "durationTicks", "targetRadius", "lifetimeTicks", "moveSpeed"]
    text = "".join(f"{k}={MODE_INT[r[k]] if k == 'mode' else r[k]}\n" for k in keys)
    return hashlib.sha256(text.encode("utf-8")).hexdigest(), text


def center_x(t, r, tick):
    if r["mode"] == "static":
        return t["cx"]
    lo, hi, _, _ = bounds(r["targetRadius"])
    v = r["moveSpeed"] * SUB // r["tickRate"]
    S = hi - lo
    P = 2 * S
    u = (t["cx"] - lo) + t["dir"] * v * (tick - t["spawnTick"])
    m = ((u % P) + P) % P
    return lo + (m if m <= S else P - m)


class Sim:
    def __init__(self, r, seed):
        self.r, self.rng = r, Rng(seed)
        self.b = bounds(r["targetRadius"])
        self.targets, self.decisions = [], []
        self.hits = self.misses = self.expired = self.rejected = 0
        self.acq = []
        self.active = None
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
        d = -1 if self.rng.next_i32(0, 2) == 0 else 1
        t = dict(id=len(self.targets), spawnTick=tick, cx=cx, cy=cy, dir=d)
        self.targets.append(t)
        self.active, self.sched = t, None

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
                self.active, self.sched = None, b + 1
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
        if a and (x - center_x(a, self.r, tick)) ** 2 + (y - a["cy"]) ** 2 <= (self.r["targetRadius"] * SUB) ** 2:
            self.hits += 1
            self.acq.append(tick - a["spawnTick"])
            self.active, self.sched = None, tick + 1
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
        return dict(replaySchemaVersion=1, rulesetVersion=1, simulationVersion=1, generatorVersion=1,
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
    print(rules_hash(RULES["static"])[0], rules_hash(RULES["moving"])[0])


main(sys.argv[1])
```

## Generated

`static_all_miss`, `static_mixed`, `moving_mixed`, `moving_wall_reflection`, `aborted_restart` and
`event_based_static` are written by `FixtureWriter` (tests/Simulation.Tests) only when `PA_WRITE_FIXTURES=1`:

```
PA_WRITE_FIXTURES=1 dotnet test tests/Simulation.Tests --filter FullyQualifiedName~FixtureWriter
```

Commit them and review the diff. CI never sets the variable; the replay tests fail when a fixture is missing.

## Must fail

`unsupported_schema.json` has `replaySchemaVersion: 99` and must throw `UnsupportedReplayException`.
