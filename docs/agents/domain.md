# Domain Docs

How the engineering skills should consume this repo's domain documentation when exploring the codebase.

PrecisionArena is a **single-context** repo: one glossary at the root and one decisions folder. Shared code (`shared/Simulation`, `shared/Protocol`, `shared/ClientCore`), the Godot client (`client/`) and the dev tooling all speak the same language, so there is no `GLOSSARY-MAP.md`.

## Before exploring, read these

1. **`GLOSSARY.md`** at the repo root: the canonical domain vocabulary (rounds, ticks, shots, decisions, rulesets, replays, workstreams).
2. **`docs/decisions/`**: ADRs touching the area you're about to work in. ADRs use this folder, not `docs/adr/`, because the piece C plan (C4) already fixes `docs/decisions/0001-engine-runtime-renderer.md` and `docs/decisions/0002-rules-time-and-session-boundary.md` and the README links there. Number new ADRs sequentially after the highest existing one.
3. **The spec for the piece you're touching**, in `docs/superpowers/specs/`:
   - piece A (M1–M3), engine-free Simulation and Protocol: `2026-11-16-phase1-core-spec.md`
   - piece B (M4–M5), Godot practice loop, ClientCore and persistence: `2026-11-17-phase1-client-spec.md`
   - piece C (M6–M7), exports, baseline, research and acceptance: `2026-11-19-phase1-export-acceptance-spec.md`

   Each spec has a matching implementation plan in `docs/superpowers/plans/`. Those plans are long (5,000+ lines), so search them rather than reading them whole.
4. **Background, only when the spec defers to it:** `Phase_1_Development_Plan.md` (the parent plan, cited as "parent §N") and `Precision_Arena_Development_Plan_v0.1.md` (the roadmap with workstreams P0–P6 and research milestones R0/R1).

If any of these don't exist yet (`GLOSSARY.md` may be sparse, and `docs/decisions/` is created in piece C's M7), **proceed silently**. Don't flag their absence and don't suggest creating them upfront. The `/domain-modeling` skill adds terms and ADRs lazily as they get resolved.

## Precedence

When sources disagree, the more specific one wins:

1. An accepted ADR in `docs/decisions/`
2. The piece spec (each spec states that it wins over the parent plan for its piece)
3. The parent `Phase_1_Development_Plan.md`
4. The roadmap `Precision_Arena_Development_Plan_v0.1.md`

Later piece specs treat earlier ones as fixed inputs. Piece B and C must not change Simulation or Protocol behaviour, DTO shapes or golden fixtures.

## File structure

```
/
├── GLOSSARY.md
├── docs/
│   ├── decisions/                 ← ADRs (0001-…, 0002-…)
│   ├── superpowers/specs/         ← per-piece specs (normative)
│   ├── superpowers/plans/         ← per-piece implementation plans
│   ├── toolchain-manifest.md      ← pinned toolchain record
│   └── phase_1_test_checklist.md  ← manual checks with hardware used
├── Phase_1_Development_Plan.md    ← parent plan
├── Precision_Arena_Development_Plan_v0.1.md  ← roadmap (P0–P6)
├── shared/{Simulation,Protocol,ClientCore}/
├── client/                        ← Godot .NET project
└── tests/
```

## Use the glossary's vocabulary

When your output names a domain concept (in an issue title, a refactor proposal, a hypothesis, a test name), use the term as defined in `GLOSSARY.md`. Don't drift to synonyms the glossary explicitly avoids. For example, say "acquisition time", not "reaction time"; "decision", not "result", for a single shot's outcome; and "Local Practice", never "verified", for any Phase 1 score.

If the concept you need isn't in the glossary yet, that's a signal: either you're inventing language the project doesn't use (reconsider) or there's a real gap (note it for `/domain-modeling`).

## Flag ADR and spec conflicts

If your output contradicts an existing ADR or a piece spec's normative Rules section, surface it explicitly rather than silently overriding:

> _Contradicts ADR-0002 (rules, time and session boundary), but worth reopening because…_

Once M7 is done, changing a pinned version, ruleset or limit needs a new ADR, plus a version bump where the versioning rules call for one. Propose the ADR; don't just edit the value.
