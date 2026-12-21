# PrecisionArena

- [Development plan](Precision_Arena_Development_Plan_v0.1.md) — overall roadmap and research direction.
- [Phase 1 development plan](Phase_1_Development_Plan.md) — scope, Godot architecture, language stack, proposed file tree, milestones, and acceptance criteria.
- [Toolchain manifest](docs/toolchain-manifest.md) — M0 record: pinned editor, SDK and templates, hashes, build and export results, and the remaining clean-machine check.
- [Piece A spec](docs/superpowers/specs/2026-11-16-phase1-core-spec.md) and [plan](docs/superpowers/plans/2026-11-16-phase1-core.md) — engine-free Simulation and Protocol, build, tests and CI (M1–M3, complete).
- [Piece B spec](docs/superpowers/specs/2026-11-17-phase1-client-spec.md) and [plan](docs/superpowers/plans/2026-11-17-phase1-client.md) — Godot practice loop, local session adapter, persistence and hardening (M4–M5).
- [Piece C spec](docs/superpowers/specs/2026-11-19-phase1-export-acceptance-spec.md) and [plan](docs/superpowers/plans/2026-11-22-phase1-export-acceptance.md) — Windows exports and their checks, clean-machine run, instrumentation and performance baseline, R0/R1 research spikes, acceptance and P2/P3 handoff (M6–M7).
- [Phase 1 test checklist](docs/phase_1_test_checklist.md) — manual play, focus, display, input and persistence checks with the hardware used.

## Ranked server development

Ranked wire v3 uses `/ranked/v1`. The server saves each result and replay together before confirming it. See [ADR-0004](docs/decisions/0004-ranked-durable-results.md) for compatibility and [ranked administration](docs/ranked-admin.md) for inspection, backup and recovery.

For local development, run these PowerShell commands from the repository root to select a disposable database under the ignored `artifacts/` directory.

~~~powershell
New-Item -ItemType Directory -Force -Path (Join-Path $PWD 'artifacts') | Out-Null
$env:Ranked__DatabasePath = Join-Path $PWD 'artifacts/ranked-dev.sqlite'
$env:Ranked__ListenAddress = '127.0.0.1'
~~~

The server also needs a PFX certificate at `Ranked__CertificatePath` and the [Steam server runtime](docs/toolchain-manifest.md#steamworks). For automated checks, `pwsh tools/test.ps1` uses temporary databases, test certificates and fake Steam identities. Keep production data in a restricted directory outside the publish tree so deployments preserve it.
