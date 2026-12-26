# Phase 3 · Client protection research

**Option C selected · Step 1A passed · Steps 1B and 2 accepted · Step 3 authorized for research · 2026-12-26**

Phase 3 takes the [P3 workstream](../../../Precision_Arena_Development_Plan_v0.1.md) through **R4**. The owner selected research into the custom VM, staged loading and variation as part of the scope. Which layers ship depends on the results. [Both live 1A runs passed](../../../research/nativeaot_steam_signin.md). The owner accepted [Step 1B](../../../research/nativeaot_client.md) on 2026-12-26 with the reported failures and outstanding checks recorded. NativeAOT remains opt-in. The [Step 2 report](../../../research/package_integrity.md) covers the signed research packages and native comparator. Production signing and release selection remain open.

## Problem and outcome

The ordinary Windows export exposes readable game assemblies. In [R0](../../../research/export_inventory.md), a changed DLL and a changed PCK could each pass the startup probe without a warning. A release owner wants to know how much harder it is to understand or change one selected routine in each build, what that costs players, and whether an update can still be diagnosed and rolled back.

Build a sequence of comparable Windows x64 packages. Give players useful feedback about damaged installs. Keep Local Practice available offline, preserve existing player data and leave the server in charge of Ranked. Deliver a working research prototype and an internal evaluation that can recommend **keeping, revising or dropping each layer**. A negative finding is useful. Skipping the experiment leaves that question open.

### What players and operators should see

1. As a returning player, I can open my existing History, finish a practice round with Steam closed and verify my replay after an upgrade or rollback.
2. As a player with a damaged install, I get one plain-language warning, a repair action and a working route to practice whenever the game can start.
3. As a Ranked player, I can use the same Steam login, play Chaos and see the same official standings rules in every candidate.
4. As a player, I can tell the difference between a package warning, a Steam sign-in failure and an unconfirmed save. None accuses me of cheating.
5. As an operator, I can identify the exact candidate and reproduce its policy decision without collecting player files or exposing signing material.
6. As a reviewer, I can repeat the same comparison against the simpler build and tell whether the extra work survived a second release.

## Sequence and evidence

The [R1 summary](../../../research/r1_summary.md) records what actually ran. The 16–30+ person-week estimate includes the first 4–7 person-weeks for steps 1–3. Revisit both after step 3. The owner selected the scope. The repair policy, key custody, VM limits, experiment timings and benefit threshold below are proposals for review.

| Order | Deliverable | Evidence needed to advance |
| --- | --- | --- |
| 1A | Paired Steam sign-in experiment | Real Steam OK and matching welcomes, negative controls, cancellation and repeat login. On failure keep the ordinary export and review the cause. |
| 1B | [NativeAOT client](2026-12-25-nativeaot-client-design.md) | Real game, compatible files, verified packages, live rounds, baseline and rollback. An alternate baseline after an AOT failure needs an explicit decision. |
| 2 · Finish R1 | Signed package and native policy | Reproducible signed inventory, safe failure cases, truthful claim and identical server decisions. |
| 3 | Baseline report | Matched ordinary, AOT and AOT plus native results. Freeze the workload and comparison method before building the VM. |
| R2 | Fixed VM and module loader | Reference equivalence, bounded rejection and comparison against the native policy. |
| R3 | Staged use and variation | Measure each change against a fixed VM, including teardown and cross-build reproducibility. |
| R4 | Integrated candidate and final report | Compatibility, costs, independent review, upgrade and recovery rehearsal. Record a disposition for each layer. |

The step 3 comparison sets the baseline for R2. Even if the fixed VM shows no benefit, a correct, bounded version can serve as the research control for R3. A layer that fails correctness or safety stays isolated until repaired. A layer without demonstrated benefit stays out of the release recommendation.

## From launch to an official result

**Launch.** Godot constructs the existing [protection session](../../../shared/ClientCore/Protection/ProtectionSession.cs) through `AppServices` and `ProtectionGuard`. Ordinary development builds keep `UnprotectedSession`. In a package with integrity checks, initialization schedules one bounded check outside input, frame and simulation work. The menu can open while it runs. Publish immutable snapshots. A timeout ends the check as unavailable. Discard late completions after cancellation or disposal. Keep practice round hooks lightweight. They have no authority over a Ranked connection.

**Warn and recover.** If files differ, show “Some game files are missing or changed. Extract a fresh copy into an empty folder. You can still practice.” If the check could not finish, say “The game couldn't check its files. You can still practice.” Surface the message once in the menu, defer it during play and keep existing save errors visible. A fresh launch checks again. Never delete, repair or upload files automatically. The game cannot display a warning when Windows or Godot cannot start. Test those cases with the package checker and recovery instructions.

**Sign in.** [Main](../../../client/app/Main.cs) supplies the current claim to [RankedCoordinator](../../../shared/ClientCore/Ranked/RankedCoordinator.cs) on each open. The worker checks the parsed host, port, pin and build against the embedded selection before requesting a Steam identity. Only opening Ranked starts Steam. The existing `hello.protectionStatus` contract allows 1–32 printable ASCII characters. Sign-in never waits for the background check.

| Advisory claim | Meaning at sign-in |
| --- | --- |
| `none` | Ordinary or AOT-only export without a checker |
| `checking` | Work still in progress |
| `files_match` | The signed inventory and all required files matched |
| `files_changed` | A required file is missing, changed or from another build, or an unexpected executable is present in a controlled package directory |
| `check_unavailable` | Authenticity or coverage could not be established, including a failed check or unreadable file |

Keep provider, runtime health and local reason separate. An invalid signature yields `check_unavailable`. Never trust entries from an unauthenticated manifest. A known difference in a valid inventory takes precedence over unreadable entries. An optional policy failure cannot turn a mismatch into a match. Freeze the claim for this connection. A later completion updates local feedback and the next sign-in only.

**Play and store.** The [connection](../../../server/PrecisionArena.Server/Connections/PlayerConnection.cs) already captures build, claim and protocol in `ClientClaims`. Keep these with the ranked replay and round row. [Stored audit](../../../server/PrecisionArena.Server/Storage/StoredAudit.cs) checks agreement between the two copies. Accept older `none` and unknown well-formed claims as opaque data. A client can lie. No claim affects admission, blocks, targets, shots, scoring, moderation, eligibility or tie order. No new message, schema, Board or replay version is needed.

Preserve [ADR-0003](../../decisions/0003-ranked-server-dotnet-round-channel.md), [ADR-0004](../../decisions/0004-ranked-durable-results.md) and [live Steam acceptance](2026-12-24-live-steam-rounds-design.md). Keep explicit Steam OK, pin checks, pre-bind WSS fallback and the server commit before an official result. Normal prerequisites still apply. A missing Steam runtime or invalid endpoint can prevent Ranked. A package warning alone cannot. No fallback may load unverified protection code, weaken the pin or substitute a different destination.

**Example.** If the optional protection library is missing, skip loading it and show the generic repair warning. A player who signs in after the check sends `files_changed`. A player already signed in with `checking` keeps that claim until reconnecting. Both can complete a Ranked round with the same eligibility. Neither case writes to practice History.

## Step 2 · Package integrity and the native baseline

The [research runner](../../../tools/package_integrity.ps1) generates one transient ECDSA P-256 signer per export. Offline, loopback and hosted packages each have their own embedded public key and identity. The [bootstrap](../../../shared/ClientCore/Protection/PackageInspection.cs) authenticates a fixed inventory, then holds the verified library open through the native recommendation. Only the main menu consumes warnings. [Reproduction and recovery](../../../research/package_integrity.md) cover the tested profile and the remaining limits.

### What the signature covers

1. Complete any binary signing before preserving a clean export with passing inventory and provenance checks. Use separate package identities for offline, loopback Ranked and hosted Ranked. Stage the final executable, game library, PCK, protection library, optional modules, guides and notices. Include the SDK DLL, App ID and final endpoint configuration only in Ranked packages.
2. Produce a versioned manifest containing product, platform, build ID, package kind, policy and ABI versions, signing key ID and a sorted list of package-relative names, lengths and SHA-256 digests. Sign the exact manifest bytes using a maintained signing library. Exclude only the manifest and its detached signature from the list. Compute the archive checksum last.
3. Verify the finished archive against its expected build and package kind, the preserved export, the approved Ranked endpoint and Steam digest. Teach the [Ranked package checker](../../../tools/DevTools/Exports/RankedPackage.cs) the exact signed additions as a separate profile. Preserve byte comparison with the baseline and reject missing, extra, duplicate or unsafe entries. Rehearse a failed rebuild without replacing the previous good archive. Packaging errors stop distribution.
4. At startup use the release public key and build ID embedded in the client before the export is signed. Verify the size-bounded signature input before interpreting paths. Reject unknown versions, duplicate or case-colliding paths, absolute paths, traversal, alternate streams and escapes through links or reparse points. Bound file count, sizes and total work using the release inventory. Only look for unexpected executable files in the package root and game library directory. Constrain checks to shipped content. Exclude user data, saves, logs and unrelated PC files.
5. Verify the optional native library against the authenticated inventory **before loading it**. Use its fixed local path, guard against replacement between check and load and reject unsupported ABI versions. Skip it on uncertainty. Never ask a DLL to establish its own authenticity. Check the exact bytes used by the module reader too. This cannot establish the integrity of code already running. A complete, previously signed older package can still be internally consistent.

**Key custody is open.** The proposed custodian is the owner, using a release machine outside Git and CI plus a separately secured backup. CI uses disposable test keys that release clients reject. Decide the library and key format, restore drill, overlap for rotation and replacement procedure before signing. If custody is in doubt, stop signing and distributing, replace the trusted key through a separately verified release and retest restore and rollback. Keep signing, module encryption, TLS, Steam and round secrets separate. A client receives no signing private key or future target material.

### One routine to compare

The bootstrap owns manifest verification, file observations and the coarse claim. The selected routine turns a **fixed vector of observations** into a **local repair recommendation**. This keeps signatures, hashing, Steam, UI and the game's rules outside the experiment. It also gives the VM and native version exactly the same job.

| Input group in priority order | Example evidence | Local output when this is the first affected group |
| --- | --- | --- |
| Core game | Executable, game library or PCK differs | Re-extract the complete game |
| Ranked dependencies, when present | Wrong App ID, Steam DLL or endpoint file | Restore the matching Ranked package |
| Protection | Missing module or incompatible policy | Re-extract the complete matching package |

Supply one observation per group. If several files differ, use `missing`, `wrong_version`, `changed`, then `unreadable` in priority order. Otherwise use `match`, or `not_applicable` for a group absent by design. Include the guide and notices in the core group. Return the first affected group, its reason and a bounded action code. All applicable groups matching yields no repair action. Invalid input or a missing policy leaves the generic warning in place. Retain only the group summaries needed for the recommendation.

Use the [R1 bridge](../../../research/native_bridge.md) shape for the native policy. A small Windows x64 `/MT` library exposes a versioned C interface with fixed-width values, caller-owned buffers and explicit success or failure. The library retains no pointers. The interface carries no callbacks, paths, Godot objects or Steam data. Missing, invalid, incompatible or failing libraries yield safe local feedback. A managed exception guard cannot recover a native process crash. A crash fails the candidate.

## R2 · Fixed VM and module loader

- Use the step 2 decision table as the single policy definition. Compile it offline into a versioned intermediate form and then a data-only module. Support only bounded input reads, constants, comparisons, forward branches and a result. No loops, recursion, native calls, filesystem, network, dynamic code generation or raw memory access. Keep a readable reference in tests and a separately built native comparator. Neither goes into the VM package.
- Start with one fixed interpreter. Proposed limits are 64 KiB per module, 32 fixed-width slots, 4,096 executed instructions and one result. Define slot types, valid enums, initialization and terminal paths in the format. Validate lengths, offsets, instruction boundaries, operands, forward targets, version and all reachable exits before execution. Enforce limits again at runtime. Any fault discards the result and ends that invocation.
- Bind the module identity, build, ABI, policy version, variant and lengths into its signed, authenticated envelope. Use a maintained [AES-GCM implementation](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.aesgcm.encrypt?view=net-10.0) with a unique nonce for each operation under a key. Verify the envelope signature and authenticate the whole module before interpreting it. Reject unknown keys and mismatched context. A local laboratory key makes R2 reproducible and is assumed observable by the client.
- Test all 216 combinations of the six observations across three groups, including invalid combinations for each package kind. Compare outputs with the reference and native build, then run seeded randomized and malformed cases. Test truncated, oversized, mismatched, corrupted and incompatible envelopes, invalid programs and exhausted limits. Require zero mismatches, hangs, crashes, invalid accesses or accepted unauthenticated inputs. Check that no plain policy alternative, compiler or private mappings ship.
- Measure both the policy and the observable effect at the host interface. A more complicated interpreter earns no credit if a reviewer can change the same outcome just as easily. Keep the simpler native build available as a separate rollback package.

## R3 · Staged loading and variation

Change one factor per comparison. Keep the same policy, inputs, output and generic offline warning in every run.

| Experiment | What changes | What would justify it |
| --- | --- | --- |
| Session-gated loading | Defer optional policy activation until the current Ranked connection receives its matching `welcome`. Compare with R2 loading at startup. | Less time with readable policy data resident, measured against the extra activation time and any lost offline detail. |
| Bounded decoding | Compare full-module activation with independently authenticated, length-bounded windows under a signed index. | Lower peak readable bytes and shorter exposure without extra stalls or lost diagnostics. |
| Build variation | Produce at least two releases from recorded recipes, with different validated bytecode representations. Hold runtime selection fixed. | Less reuse of earlier analysis on the second release relative to the fixed VM control. |
| Runtime variation | Select one of a small set of prevalidated equivalent variants at activation. Hold the package constant. | Repeatable additional benefit beyond build variation with reliable crash reproduction. |

**Lifetime.** The signed package check still runs offline. In the deferred experiment, it provides the generic warning as soon as a problem is known. Only the optional recommendation waits for sign-in. The Ranked coordinator owns a cancellable activation for its current attempt. A welcome permits one activation bound to that attempt, build, module version and a deadline. Start with a proposed 30 s deadline from welcome. If checks are still pending, consume their summary only if it arrives before expiry. A local gate is observable by the player. It makes no claim of remote attestation. Keep the first experiment on wire v3 with local test material. Server delivery of session keys would require a separate protocol and custody design.

**Use and teardown.** Authenticate each window with its identity, index, order and length bound to the module before use. Verify legal program transitions across windows and preserve one execution budget for the entire invocation. Do work off the play path. Discard late or duplicate results. On completion, expiry, sign-out, replacement, withdrawal, disconnect or shutdown, cancel outstanding work, invalidate handles and best-effort clear temporary buffers. No guaranteed erasure on a player-controlled PC. A reconnect starts fresh. Failed activation never delays a countdown, retries during a round or changes an earlier claim.

**Reproduction.** Archive the source and toolchain revisions, recipe, private variation seed, variant mapping, pre-sign artifact hashes and symbols under the build ID. Validate all emitted variants before signing. Reproduce a selected failure from the private record. Never derive variation from player identity, input or the round key.

## Evaluation and release decision

### Matched comparison

The owner accepted [Step 2](../../../research/package_integrity.md) and authorized Step 3 on 2026-12-26. The [frozen workload](../../../research/step3_protocol.md) separates automated reviewers, independent people and the foreground run. The [background results](../../../research/step3_baseline.md) cover two automated sessions and headless checks. The owner deferred desktop use. Preserve this baseline for review before starting R2.

Internal review exports expose synthetic decisions only to their headless study command. Separate cost copies attach timing diagnostics to the existing Ranked session, save only a timing report for the matching official result and restrict the endpoint to the disposable loopback host. Ranked continues to own its result and replay. No study command, automatic input or Ranked timing capture is enabled in ordinary builds.

1. Measure the ordinary and AOT-only game exports without adding the checker. For the timed policy tasks, build separate internal copies of both with the same reference policy and fixtures. Compare these with AOT plus the native library, the fixed VM, the staged VM and each variation. Report the unmodified exports separately because they lack the routine being timed.
2. On the project's own isolated builds, time how long it takes to locate the policy, correctly predict held-out cases and demonstrate a changed local recommendation on a synthetic damaged package. Also measure time to observe usable policy data during execution and how much work carries over to a second build. Record successful shortcuts, failures and whether the independent package warning survives. No live service or third-party binaries are targets.
3. Before timing any build, fix the tasks, success criteria, tools, prior knowledge and time cap. Use fresh reviewers or counterbalanced build order and new equivalent fixtures. Start with two independent matched comparisons with a 60-minute cap per task and build. Report raw times, capped attempts, setup cost and learning effects. An unfinished task gives a lower bound only.
4. **Proposed benefit test.** Require at least 25% more time to achieve the same observable change in both comparisons against the simpler control, with no equally quick alternate route. If the control reaches the cap, call the comparison inconclusive. If only the candidate reaches the cap, count it only when its lower bound clears the threshold. For variation, repeat on a new build after giving reviewers their previous notes. Record shorter exposure separately. A byte difference or reduced residence alone cannot qualify a layer for release. Report mixed or insufficient evidence as inconclusive.

### Performance and compatibility

Repeat the [Piece C baseline](2026-11-19-phase1-export-acceptance-spec.md) runs B1–B4 with a named reference PC, actual GPU, power mode, display, polling rate, VSync and diagnostics held constant. Discard warm-ups and alternate builds. Add the same full Ranked workload on both transports. Compare each increment with its immediate control and the total stack with the ordinary export. Record sample counts and full results, including existing baseline misses.

| [Roadmap §10](../../../Precision_Arena_Development_Plan_v0.1.md) target | Evidence |
| --- | --- |
| 144 FPS, P99 frame interval ≤6.94 ms and ≤5% increase | Frame and input latency distributions, stalls, drops and zero unresolved shots. Report any absolute miss even if relative cost is small. |
| P99 main-thread protection work ≤0.5 ms per frame | Attribute menu, activation, round and teardown separately. No synchronous disk or network work in input callbacks. |
| ≤1 s additional initialization and ≤50 MB extra resident memory | Time to visible menu and check completion, peak and steady memory. Include package, patch and symbol sizes and maintenance time. |
| Zero correctness regressions | Golden replays, VM equivalence, official results, audit, History and Board ordering. Compare identical synthetic rounds with every claim, including a forged match and an unknown valid value. |
| Zero exclusions caused by policy | Exercise valid, damaged and unavailable cases. Send only the existing claim. No new telemetry or enforcement. Report any false warnings separately. A small soak cannot establish a population false-positive rate. |

### R4 · Integrated rehearsal

- Run clean-machine installs, interrupted updates and full-package rollback using private candidates. Start with a two-hour soak including ten sign-in and sign-out cycles and five complete rounds per transport. Exercise supported Windows configurations, overlays, capture tools, assistive input, security products, high polling rates, changed working directories, Steam unavailable and repeated login, disconnect and quit. Record versions, duration, sample counts, false warnings and crashes.
- Use existing protection, export, Ranked package, handshake, channel, storage and replay tests. Add fixtures for changed DLL and PCK, missing or mixed versions, wrong signing key, invalid paths, interrupted reads, ABI errors, malformed modules, stale activations and recovery. Check user-facing warnings and the persisted claim end to end. Rehearse an unavailable checker while a normal Ranked round still earns an official result.
- Stage a new version separately. Validate its inventory, signature, endpoint, login and practice before switching. Interrupt staging and verify the previous installation remains usable. On regression restore the last compatible complete package, keeping History, the host, its pin, Board and database intact. Never mix modules from different builds. If no compatible package exists, pause distribution.
- Have an independent reviewer evaluate the release-equivalent package without private diagnostics. Deliver a reproducible internal report listing build identities, evidence per layer, observed limits, residual risks, costs, rollback results and an updated estimate. Distinguish lab results from manual or hosted checks still pending. The owner decides what to ship after review.

## Out of scope

PCK encryption, custom Godot templates, engine forks, a general C# compiler, self-modifying native code, kernel drivers, scanning other processes, new player telemetry, automatic sanctions and public rollout. P3 cannot prevent aim automation outside the game. Client anti-cheat and behavioural detection remain P4 and P5. Phase 1 closeout and the outstanding [Phase 2 checks](../../phase_2_test_checklist.md) keep their own acceptance criteria.
