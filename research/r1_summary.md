# R1 results and Phase 3 scope

**2026-12-26 · Option C selected · Step 1B accepted by the owner.** Phase 3 covers the full P3 protection research workstream through R4. [Both live Step 1A runs passed](nativeaot_steam_signin.md). The [Step 1B candidate](nativeaot_client.md) remains opt-in for Windows x64. The ordinary release remains the default.

## Results

| R1 experiment | What ran | Consequence |
| --- | --- | --- |
| [NativeAOT](nativeaot_feasibility.md) | The small project passed. The game exported and passed the binding probe, then stopped before the menu with existing history. | [Step 1B](nativeaot_client.md) fixed the four JSON paths and added a normal launch check. |
| [Native bridge](native_bridge.md) | The versioned C interface worked. The `/MD` case on a clean PC remains untested. | Use a small `/MT` library for the native comparison. |
| [Signed files and native policy](package_integrity.md) | Three Windows x64 package kinds passed. Changed and unavailable files gave separate feedback. All 216 policy inputs matched the reference. | Use this build as the native control for Step 3. Keep the claims advisory. |
| [Custom templates and PCK encryption](custom_template_pck_coverage.md) | The templates and encryption worked. The game code stayed outside the pack. | Keep stock .NET templates and include the PCK in the integrity check. |

The small project's file count fell from 194 to 3 and its median headless start-to-exit time from 461 to 176 ms. The real game's results are separate. [R0](export_inventory.md) found that changed files could pass the startup probe without warning.

## What the owner selected

Build and evaluate the custom VM, staged loading and variation. The simpler native implementation comes first because the VM has to improve on it. The comparison decides what earns a place in a release. A negative result still answers the research question.

| Order | Work | Evidence to bring back | Person-weeks |
| --- | --- | --- | ---: |
| 1 | [NativeAOT client](../docs/superpowers/specs/2026-12-25-nativeaot-client-design.md) | 1A passed. Both 1B exports completed practice and Ranked Chaos on both transports. Both aborted on Steam exit with the wrong reason. The [fullscreen comparison](nativeaot_performance.md) met 144 FPS. VSync-off frame P99 rose 20%. Clean Windows remains open. | 1–2 |
| 2 | [Finish R1 distribution work](package_integrity.md) | Owner accepted the signed research candidate on 2026-12-26. A disposable signer binds each build to one package kind. | 2–3 |
| 3 | Compare ordinary, AOT and native builds | Repeatable tasks, costs and a native baseline for R2 | 1–2 |
| R2 | Custom VM and module loader | Same policy, validated interpreter, signed and encrypted module, comparison with native | Included below |
| R3 | Staged loading and variation | Session lifetime, bounded decoding, build and runtime variants measured separately | Included below |
| R4 | Integrated evaluation | Independent review, compatibility, update and rollback evidence, release recommendation per layer | Included below |

**Estimate for the [Phase 1 handoff](https://github.com/Koh-Henry/PrecisionArena/issues/30)** — 16–30+ person-weeks for all of P3, including 4–7 for steps 1–3. These are planning estimates from the [roadmap](../Precision_Arena_Development_Plan_v0.1.md) and engineering judgement. Re-estimate after the comparison. R1 measured feasibility only.

## Decisions still to make

- **Step 3 authorized.** The [frozen workload](step3_protocol.md) defines the comparison against the accepted native baseline. Review the evidence before R2.
- **Step 1B follow-up.** Track the shared Steam exit classification, the VSync-off regression and the [remaining checks](nativeaot_client.md#remaining-checks) for clean Windows, physical input and Ranked timing.
- **Before production signing.** Name the key custodian and agree on backup, recovery and rotation. The proposal uses the owner's release machine, outside Git and CI.
- **Before distribution.** Decide which measured layers to retain. The server continues to own all official results. A client can misreport its status. External aim automation remains a separate detection problem under P5.

PCK encryption, custom export templates, engine changes and self-modifying code stay out of scope. The original observations and build IDs remain in the [experiment log](experiment_log.md).
