# PrecisionArena

- [Development plan](Precision_Arena_Development_Plan_v0.1.md) — overall roadmap and research direction.
- [Phase 1 development plan](Phase_1_Development_Plan.md) — scope, Godot architecture, language stack, proposed file tree, milestones, and acceptance criteria.
- [Toolchain manifest](docs/toolchain-manifest.md) — M0 record: pinned editor, SDK and templates, hashes, build and export results, and the remaining clean-machine check.
- [Piece A spec](docs/superpowers/specs/2026-11-16-phase1-core-spec.md) and [plan](docs/superpowers/plans/2026-11-16-phase1-core.md) — engine-free Simulation and Protocol, build, tests and CI (M1–M3, complete).
- [Piece B spec](docs/superpowers/specs/2026-11-17-phase1-client-spec.md) and [plan](docs/superpowers/plans/2026-11-17-phase1-client.md) — Godot practice loop, local session adapter, persistence and hardening (M4–M5).
- [Piece C spec](docs/superpowers/specs/2026-11-19-phase1-export-acceptance-spec.md) and [plan](docs/superpowers/plans/2026-11-22-phase1-export-acceptance.md) — Windows exports and their checks, clean-machine run, instrumentation and performance baseline, R0/R1 research spikes, acceptance and P2/P3 handoff (M6–M7).
- [Phase 1 test checklist](docs/phase_1_test_checklist.md) — manual play, focus, display, input and persistence checks with the hardware used.
- [Ranked foundation spec](docs/superpowers/specs/2026-11-27-ranked-foundation-design.md) and [plan](docs/superpowers/plans/2026-11-28-ranked-round-and-network-gate.md) — Phase 2 design, the server-run ranked round and the network gate.
- [Ranked round channel spec](docs/superpowers/specs/2026-11-29-ranked-round-channel-design.md) and [plan](docs/superpowers/plans/2026-11-29-ranked-round-channel.md) — DTLS over UDP for round messages, with WSS as the fallback.
- [Ranked Steam login spec](docs/superpowers/specs/2026-12-11-ranked-steam-login-and-hardening-design.md) and [plan](docs/superpowers/plans/2026-12-11-ranked-steam-login-and-hardening.md) — Steam sign-in and server hardening.
- [Ranked storage and board spec](docs/superpowers/specs/2026-12-21-ranked-storage-and-board-design.md) and [plan](docs/superpowers/plans/2026-12-21-ranked-storage-and-board.md) — stored results, the leaderboard and local administration.
- [Ranked Godot client spec](docs/superpowers/specs/2026-12-21-ranked-godot-design.md) and [plan](docs/superpowers/plans/2026-12-21-ranked-godot.md) — Ranked Chaos in the game.
- [Live Steam rounds spec](docs/superpowers/specs/2026-12-24-live-steam-rounds-design.md) and [plan](docs/superpowers/plans/2026-12-24-live-steam-rounds.md) — hosting and live acceptance of Ranked Chaos.
- [Phase 2 test checklist](docs/phase_2_test_checklist.md) — manual ranked checks: Steam sign-in, storage, the game client and live acceptance.
- [Phase 3 scope and R1 findings](research/r1_summary.md) · [Protection research design](docs/superpowers/specs/2026-12-25-phase3-protection-design.md) · [NativeAOT client design](docs/superpowers/specs/2026-12-25-nativeaot-client-design.md) · [Step 1B game results](research/nativeaot_client.md) · [Step 2 signed packages and native policy](research/package_integrity.md) · [Step 3 comparison](research/step3_baseline.md). Both Windows x64 candidates are opt-in. The ordinary release remains the default.
- [Product](PRODUCT.md) — users, purpose and product principles.
- [Design](DESIGN.md) — the Neon Arcade UI tokens and rules.
- [Glossary](GLOSSARY.md) — the project's terms.

## Ranked server development

Ranked wire v3 uses `/ranked/v1`. The server saves each result and replay together before confirming it. See [ADR-0004](docs/decisions/0004-ranked-durable-results.md) for compatibility and [ranked administration](docs/ranked-admin.md) for inspection, backup and recovery.

For local development, run these PowerShell commands from the repository root to select a disposable database under the ignored `artifacts/` directory.

~~~powershell
New-Item -ItemType Directory -Force -Path (Join-Path $PWD 'artifacts') | Out-Null
$env:Ranked__DatabasePath = Join-Path $PWD 'artifacts/ranked-dev.sqlite'
$env:Ranked__ListenAddress = '127.0.0.1'
~~~

The server also needs a PFX certificate at `Ranked__CertificatePath` and the [Steam server runtime](docs/toolchain-manifest.md#steamworks). For automated checks, `pwsh tools/test.ps1` uses temporary databases, test certificates and fake Steam identities. Keep production data in a restricted directory outside the publish tree so deployments preserve it.
