# Precision Arena — Development Plan v0.2

**Status:** Living research and development plan; revise after each prototype and experiment.  
**Research reviewed:** November 2, 2026.  
**Project type:** Competitive 2D mouse aim trainer with advanced anti-cheat and software-protection research.  
**Initial platform:** Windows PC, x64.  
**Core stack:** Godot 4.x .NET edition, C#, dedicated authoritative server, and a selectively native protection runtime.  
**Revision note:** Updated the original plan in place; the filename is retained for continuity. The unmodified v0.1 is preserved in `archive/Precision_Arena_Development_Plan_v0.1.md`.

The project has two connected goals: build a responsive aim trainer with trustworthy competitive scoring, and research how much layered client protection can increase the effort required to analyze or modify it. Anti-reverse-engineering is expected to be the largest and most uncertain workstream. It begins with the first prototype and continues through release; it is not a short hardening phase added at the end.

Sources support the technical findings linked below. Architecture choices, time estimates, numerical budgets, and acceptance gates are **project proposals**, not measured results or guarantees.

## 1. Changes from v0.1 and working decisions

| Topic | Revised direction |
|---|---|
| Engine and language | Godot .NET with C# replaces Unity and its IL2CPP build pipeline. Pin the exact stable engine, SDK, and export-template versions after a build/export spike. |
| Game format | A stationary, screen-space 2D aim trainer replaces the first-person 3D arena. No character movement is needed for the initial scope. |
| Existing gameplay retained | Static and moving targets, 60-second rounds, accuracy/speed scoring, personal statistics, history, and competitive leaderboards. |
| Security schedule | Establish interfaces and benchmark builds immediately; develop the protection runtime alongside gameplay and server work. |
| Custom engine | Begin with a small custom native runtime and custom Godot export templates. Expand to a maintained Godot fork when a measured requirement needs engine internals. A wholly new rendering/game engine is a separate scope decision. |
| GDScript appearance | Investigate a GDScript-facing facade or custom resource loader as an optional camouflage experiment. C# gameplay remains C#. The facade does not turn custom bytecode into ordinary GDScript or make it trusted. |
| Custom VM | Research a restricted bytecode compiler and native interpreter for selected client routines. Do not virtualize the entire game, .NET runtime, or rendering loop. |
| Staged decryption | Design package protection, module loading, session authorization, and bounded runtime decoding together, with separate responsibilities and tests. |
| Dynamic polymorphism | Include build diversity and bounded runtime variation as explicit experiments. Native self-modifying code is a later, separately gated investigation. |
| Competitive trust | Server simulation, scoring, session state, and evidence storage remain authoritative. Client reports are evidence with known limitations. |

**Working gameplay assumption:** “2D” means clicking and tracking targets on a fixed playfield, rather than a top-down shooter or platformer. An FPS-style relative-motion cursor can be explored later as a distinct ruleset.

## 2. Research conclusions that shape the architecture

1. **Godot C# is a practical desktop baseline.** It requires the .NET-enabled editor and a separately installed .NET SDK. The stable documentation reviewed still lists Godot 4 C# web export as unavailable; mobile support has qualifications. Windows is the initial release target. Do not select the ordinary non-.NET editor by mistake. [Godot C# basics][G1], [C# platform support][G2]

2. **C# compilation alone does not hide the implementation.** Managed assemblies can be inspected and decompiled; even ReadyToRun is supported by established decompilers. Production protection needs its own evaluation. [ILSpy project][R1]

3. **NativeAOT is worth testing, not assuming.** Godot's historical desktop guidance describes NativeAOT, but current compatibility must be proven on the pinned version. .NET AOT constrains dynamic assembly loading, runtime code generation, and reflection/trimming. It produces native code, which remains analyzable. [Godot desktop AOT background, January 2024][G3], [Microsoft NativeAOT][R2]

4. **PCK encryption is a packaging barrier.** Godot documents custom export-template compilation with an embedded encryption key. It protects selected packaged resources at rest; it is not a guarantee that separately exported C# assemblies or native libraries are protected. Inventory the actual output. [Godot PCK encryption][G4]

5. **Virtualization and dynamic variation are established protection techniques with established attacks.** Tigress demonstrates diverse instruction sets/interpreters and runtime mutation. Research on symbolic deobfuscation shows that some virtualized routines can be reconstructed; Loki studies resistance to several automated analysis methods. None of these results proves that an arbitrary protected game cannot be analyzed. [Tigress virtualization][R3], [Tigress dynamic mutation][R4], [Quarkslab DIMVA research][R5], [Loki, USENIX Security 2022][R6]

6. **Minimizing information sent to clients is a prevention technique.** Riot describes withholding state that clients do not need. For this game, apply that principle to unrevealed target schedules and server seeds. Once a target is visible, its location is available to a cheat through game state or pixels. [Riot Fog of War][A1]

7. **Client protection and behavior analysis solve different problems.** Process integrity can expose some modifications; plausible automated aiming can still obey every scoring rule. The architecture therefore combines prevention, client evidence, and server-observed behavior. This is consistent with Riot's published layered approach, while the specific design below is our proposal. [Riot anti-cheat engineering][A2]

8. **Commercial anti-cheat needs a product-fit check.** Epic's documentation describes client/server integration and says its anti-cheat interfaces are not DRM/obfuscation tools and are not useful for offline or solo play. Do not assume this aim trainer qualifies merely because scores reach a server. Confirm support for its exact live-session model before making a vendor a dependency. [Epic Anti-Cheat Interfaces][A3]

## 3. Scope, trust model, and limits

### 3.1 Practice and ranked play

- **Practice:** Runs locally, including offline, with local scores and configurable modes.
- **Ranked:** Requires an authenticated live session with an official authoritative server. Only server-produced results enter ranked leaderboards.
- Offline results cannot be uploaded later as verified ranked results.
- Each leaderboard identifies its mode, rules/configuration version, season, and input category.
- Custom configurations and replays are practice features unless a server explicitly runs the corresponding ranked ruleset.

### 3.2 What we are protecting

| Asset or threat | Main control | Remaining limitation |
|---|---|---|
| Official score, round length, and target validity | Server simulation and validation | A bot can submit valid actions. |
| Future target schedule | Server-only generation; minimal reveal window | Visible motion can be extrapolated; anything sent early may be inspected early. |
| Client protection routines and proprietary logic | Native isolation, obfuscation, custom VM, diversification | Execution can be traced or replaced on an attacker-controlled machine. |
| Distributed binaries and updates | Publisher signatures, signed manifests, verified updates | A compromised local verifier can be patched. |
| Runtime modifications | User-mode integrity evidence and backend correlation | Equal/higher-privilege attackers can interfere with observations. |
| Mouse automation | Input evidence and behavioral review | External vision systems and hardware-generated input may look legitimate. |
| Session credentials and replay abuse | Authenticated transport, short-lived sessions, sequence validation | A compromised endpoint can use its own live credentials. |
| Signing keys, server credentials, detection internals | Keep private material in build/backend infrastructure | Infrastructure security remains a separate responsibility. |

Assume an attacker can inspect the shipped client, attach instrumentation, modify files and memory, intercept calls, and control its local clock. Include administrator/kernel-level adversaries and external automation in the threat model, while recognizing that a user-mode prototype cannot reliably observe all of them.

The research goal is **measurable analysis cost and useful detection coverage**, not an “undecompilable” client. No client-held key, checksum, heartbeat, or custom instruction set is an independent proof of honest execution.

## 4. Godot and C# game-development foundation

### 4.1 Setup and learning sequence

1. Install a stable Godot 4.x **.NET** editor, its matching export templates, a compatible supported .NET SDK, and a C# IDE.
2. Record exact versions and hashes in a toolchain manifest. Pin the SDK with `global.json` and lock dependencies. SDK minimums are not a reason to use a runtime near end of support.
3. Complete the official first 2D game tutorial using its C# examples: nodes, scenes, instantiation, input, signals, timers, and HUD composition.
4. Replace its dodge-game mechanics with one target, one click, hit/miss feedback, and a 60-second session.
5. Export Windows x64 immediately and run on a clean machine without the SDK. Test an exported build throughout development, not only the editor.
6. Commit project files, scenes, C# sources/project files, and safe export settings. Ignore generated `.godot` caches, build output, private keys, and credentials.

The .NET editor/SDK split and C# project workflow come from [Godot C# basics][G1]; the learning sequence adapts [Your first 2D game][G5] to this project.

### 4.2 Scene composition

Proposed initial scene tree:

```text
Main
├── Arena (Node2D)
│   ├── TargetLayer (Node2D)
│   │   └── Target instances (Node2D + Sprite2D or custom drawing)
│   ├── AimCursor (Node2D)
│   └── FeedbackLayer (Node2D)
├── HUD (CanvasLayer)
│   └── Controls: score, accuracy, time, connection status
├── SessionController (C# Node)
└── InputRouter (C# Node)
```

Use separate menu, results, and settings scenes. Use `PackedScene` for reusable targets. `Area2D`/`CollisionShape2D` can support editor previews or local interactions, but ranked hit tests use shared mathematical geometry. Avoid making physics collision callbacks the scoring authority.

Keep Godot scripts thin: scene binding, presentation, audio, and input translation. Put target state, scoring, and replay math in ordinary C# classes that can run without the renderer.

### 4.3 Input, timing, and resolution

- Use `InputMap` actions for shoot, restart, pause/practice, and menus.
- Route gameplay clicks through `_UnhandledInput(InputEvent)` so UI can consume them. Handle `InputEventMouseMotion` and mouse-button events; timestamp and queue samples without blocking the input callback.
- Use a fixed logical playfield, initially 1920 × 1080 units with a preserved 16:9 aspect ratio. Convert pointer coordinates through the viewport/canvas transform; reject clicks in letterbox bars. Physical window size must not change target geometry or scoring.
- Use an absolute pointer for the first ruleset. Record input-mode configuration; do not mix absolute and relative-cursor modes in one leaderboard without calibration.
- Benchmark `Input.UseAccumulatedInput = false` for active rounds. Godot accumulates similar events by default; disabling this can improve sampling fidelity at additional CPU cost. It does **not** prove input came from hardware.
- Use `_Process` for presentation and a versioned fixed simulation timeline for game logic. `_PhysicsProcess` can drive a local fixed step, but neither frame count nor a local `Timer` decides ranked round duration.
- Use monotonic local timestamps for diagnostics and synchronization, with server time as ranked authority. Frame-dependent timer behavior must not alter results.
- Profile high-polling-rate mice, variable frame rates, DPI scaling, resize/fullscreen changes, and multi-monitor transitions.

These choices adapt Godot's [input propagation][G6], [input accumulation][G7], and [resolution management][G8] to an aim trainer.

### 4.4 Game modes and scoring

Initial modes:

- **Static click:** Acquire a stationary target before its lifetime ends.
- **Moving click:** Hit a moving target whose position is evaluated on the authoritative timeline.
- **Tracking, later:** Maintain the cursor on a moving target; define a separate hold/sample validation and scoring model before ranking it.

The first vertical slice includes one target at a time, configurable radius/lifetime, hit and miss feedback, and a results screen. Add multiple targets after overlap and target-selection rules are explicit.

A versioned `Ruleset` defines duration, geometry, spawn constraints, movement, scoring, overlap order, and shot limits. Specify the accuracy denominator, misses, expiry penalties, and reaction-time bonus cap. Prototype with a simple score and tune through playtests before freezing ranked rules. A maximum aim speed is not automatically a valid rule for an absolute cursor; implausible motion belongs in behavior analysis unless the game explicitly limits it.

Retain personal bests, hit/miss counts, accuracy, reaction-time summaries, history, and leaderboards. Difficulty should be comparable across private seeds; test the distribution of target size, movement, and travel distance.

### 4.5 C# integration and project boundaries

Godot-attached classes should follow the engine's C# naming/partial-class conventions. Use exported properties for editable scene configuration and typed C# signals/events for UI updates. Manage subscriptions when nodes are freed. These names and generated bindings become compatibility tests for obfuscation and AOT. [C# basics][G1], [C# signals][G9]

Proposed layout:

```text
client/                  Godot .NET project, scenes, presentation, input
shared/Simulation/       Pure C# geometry, motion, scoring, replay primitives
shared/Protocol/         Versioned messages, validation limits, identifiers
server/                  Dedicated Godot .NET host and private match logic
backend/                 Accounts, leaderboards, telemetry, review services
native/Protection/       Native library, optional Godot module, custom VM
tools/ProtectionBuild/   Bytecode compiler, diversification, package builder
tests/                   Simulation, protocol, export, security experiments
research/                Threat model, experiment reports, design decisions
```

Do not place a server seed, signing key, trusted-server credential, or private detection policy in shared/client assemblies. Separate server artifacts physically; a runtime “server mode” flag alone does not remove server code from a shipped client.

## 5. Server architecture and trustworthy competition

### 5.1 Initial host and protocol

Use a dedicated headless Godot .NET server first so both endpoints can use the same Godot networking integration. Godot supports `--headless` and dedicated-server export presets; strip unnecessary visuals from server exports. [Dedicated servers][G10]

Keep the simulation and DTOs independent so a plain .NET host remains possible later. Moving to it requires an explicitly supported protocol/transport adapter; do not assume a raw .NET socket service automatically understands Godot scene RPC traffic.

Prototype Godot's high-level multiplayer with ENet. Define restricted client input RPCs and server-owned result messages; derive sender identity from the connection, not an account ID supplied in the payload. Validate authorization inside handlers. Godot's authority annotations help route RPCs but do not validate the game's rules. [High-level multiplayer][G11]

**Ranked transport gate:** Benchmark a certificate-validated encrypted transport before public ranked play. Godot exposes ENet/DTLS at the `ENetConnection` layer; its setup ordering and integration with the selected peer adapter need a working spike. Plain ENet does not become encrypted just because a session token is attached. A WSS transport is an alternative if its reliable-stream latency under loss meets the game budget. Do not build a proprietary cryptographic transport. [ENetConnection DTLS][G12]

### 5.2 Match lifecycle

1. Authenticate the account and issue a short-lived session bound to the player, match, and allowed protocol/rules versions.
2. Check ranked build eligibility and protection-session status. A reported build hash is a claim, not remote attestation.
3. Server creates a private seed and a versioned deterministic target generator. Use a cryptographically suitable generator if observed outputs must not reveal future ones.
4. Agree a server-timed start after readiness checks; deliver target state with the smallest practical reveal/interpolation buffer.
5. Receive bounded input/shot messages, validate them, and compute outcomes.
6. End at the server deadline, finalize one immutable match result, and write the leaderboard entry once.
7. Store replay/evidence records and release replay access according to the information-exposure policy.

Avoid disclosing seeds or unrevealed schedules during play. Do not reuse a disclosed seed for a competitive challenge that is intended to be unpredictable. Current trajectory data may reveal near-future motion even without a seed.

### 5.3 Validation and latency compensation

Each shot includes a session/match context, unique sequence number, cursor position in logical coordinates, and timing/snapshot references. A target ID may be a hint, never proof of a hit.

The server checks:

- Authentication, session ownership, lifecycle state, protocol compatibility, message size, and request rate.
- Finite coordinates, bounds, valid timestamps/sequences, duplicate IDs, stale sessions, and malformed payloads.
- Target existence, lifetime, hit geometry, prior consumption, and the ruleset's shot interval.
- Server-observed timing and bounded rewind eligibility; reject future or excessively old events.
- That client-reported score, damage, elapsed time, or hit flags cannot become authoritative data.
- Resource limits so an invalid-input flood cannot consume unbounded simulation or replay storage.

Keep a bounded target history. Map client timestamps using measured clock-offset/RTT estimates, then constrain them against receipt time and the documented compensation window. Do not let the client choose any convenient historical target position. Define the client interpolation delay and server rewind model together.

For 2D circular targets, the shared geometry can test squared cursor-to-center distance against squared radius at the accepted time. Specify boundary rounding and ordering for simultaneous shots/expiries. Use immediate local hit feedback as provisional presentation and reconcile to server results.

**Fairness caveat:** A server cannot prove when a frame physically appeared on the player's monitor. Receipt times and reported display times differ. Test the reveal delay, latency compensation, and reaction bonus together; do not promise perfect reaction-time fairness or use one short reaction as conclusive cheating evidence.

### 5.4 Deterministic replay and data storage

- Version the generator, arithmetic, rules/configuration, schema, and simulation code.
- Use integer ticks and quantized/fixed-point coordinates for authoritative calculations where practical. Do not assume Godot physics or arbitrary floating-point math replays identically across platforms.
- Record the private seed/configuration, authoritative events, accepted/rejected inputs with reasons, timing decisions, and final score.
- Replay from recorded accepted timing decisions, rather than recalculating historical clock estimates from scratch.
- Store client telemetry separately with its origin and confidence. It must not silently become trusted replay truth.
- Keep server credentials for leaderboard writes private; clients can read authorized results but cannot overwrite official ones.

**Gate:** Replaying the acceptance corpus reproduces every authoritative hit/miss and score exactly, including supported Windows/Linux server builds if both are deployed.

## 6. Advanced anti-reverse-engineering program

### 6.1 Protection boundary and custom-engine strategy

Build a small `ProtectionRuntime` with a narrow, versioned interface for loading protected modules, running selected routines, collecting integrity observations, and managing session state.

Start as a native library called from C# through a small C ABI/P/Invoke boundary. Use GDExtension where integration with Godot objects is useful; it loads native shared libraries without recompiling the engine. Verify C# interoperability rather than assuming extension classes gain automatic strongly typed C# bindings. [GDExtension][G13]

Custom export templates are a separate step for PCK encryption and build hardening. If protection needs earlier startup hooks, a resource-loader change, or control unavailable through extensions, add a small engine module/fork. Custom .NET builds also require Godot's .NET module, generated glue, and matching managed assemblies; compiling only the C++ engine is insufficient. [Compiling with .NET][G14]

Maintain the upstream revision, patch set, security-update process, debug/release template matrix, and upgrade tests. Start with the smallest useful fork; expand only when its protection benefit exceeds the maintenance cost.

**The GDScript-looking facade:** Prototype only after the runtime works. It may expose familiar engine-facing entry points or resource names while routing selected work to the custom interpreter. It is a camouflage layer, not a parser-compatibility claim or security boundary. Do not leave a plain GDScript/C# copy of the protected routine in the production build. Keep debug mappings privately so our own diagnostics remain usable.

### 6.2 Technique selection and limitations

| Technique | Proposed use | Cost or limitation |
|---|---|---|
| Server-only sensitive operations | Seeds, official decisions, enforcement policies, signing secrets | Requires backend availability and careful protocol design. |
| Release hygiene | Remove development console/features and public symbols; retain private symbol archive | Stripping symbols does not remove managed IL or prevent native analysis. |
| Managed obfuscation | Selective renaming, string/constant hiding, control-flow changes | Must preserve Godot bindings, serialization, RPC names, reflection, and diagnostics. |
| NativeAOT | Compare against ordinary .NET export early | Dependency/trimming restrictions; not a universal replacement for obfuscation. |
| Native protection library | Isolate selected routines and platform checks | Adds ABI, memory-safety, compiler, and platform maintenance work. |
| PCK encryption | Delay casual resource extraction | Embedded key and plaintext execution remain recoverable. |
| Custom bytecode VM | Protect a small set of non-hot-path routines | Interpreter, format, and host-call boundary remain analysis targets. |
| Control-flow flattening, opaque predicates, selective MBA | Research additions to selected native/VM logic | Optimizers and analysis tools may simplify them; substantial complexity/overhead is possible. |
| Build diversification | Change bytecode encoding and interpreter variants per release | Test/reproduction burden; cosmetic changes may not disrupt semantic analysis. |
| Runtime variation | Select among validated equivalent paths and encodings | State/trace analysis still applies; correctness and performance must be measured. |
| Integrity checks | Observe protected files, native code, and module identity | A compromised checker can lie; one central “pass” flag is easy to bypass. |
| Anti-debug/instrumentation signals | Low-confidence evidence and laboratory experiments | Legitimate diagnostics can trigger them; timing/environment checks are noisy. |
| Signed distribution | Establish publisher identity and detect modified packages | Not encryption or proof of an untampered running process. |
| OS/compiler mitigations | Compatible ASLR, DEP, stack protection, CFG for native components | Exploit mitigations address memory corruption, not all cheating or reverse engineering. |

Obfuscation research motivates selective composition, not applying every transform everywhere. [Tigress virtualization][R3], [Loki][R6]  
Publisher signatures and CFG have different documented purposes. [Microsoft code signing][R7], [Microsoft CFG][R8]

### 6.3 Custom instruction set and interpreter

**Proposed first protected workload:** A small client integrity-evidence aggregation or package-policy routine with defined inputs/outputs. Server acceptance still treats its result as client evidence. Keep standard cryptographic algorithms in maintained libraries rather than inventing virtualized cryptography.

Development stages:

1. Define a restricted source subset or small DSL for selected routines. A general C#-to-custom-VM compiler with objects, exceptions, async, generics, and reflection would be a much larger compiler project.
2. Write a clear intermediate representation and bytecode format with a versioned instruction contract.
3. Build a native interpreter with bounded memory, stack/register storage, instruction budget, and an explicit allowlist of host operations.
4. Differentially test it against an unprotected reference implementation held in the test/build environment.
5. Integrate its signed/encrypted output into the release pipeline and prove the original protected implementation is absent from shipping assemblies.
6. Add diversification incrementally, retaining private build recipes and mappings for crash analysis.
7. Evaluate both static inspection and dynamic reconstruction on our own binaries.

Validate bytecode lengths, offsets, operands, arithmetic semantics, and execution limits. Malformed or mismatched modules must fail predictably. The interpreter must not expose arbitrary memory access or arbitrary native calls as a convenience.

This VM is an application interpreter, not an OS virtual machine or a hypervisor. Initially run interpreted data rather than generating executable pages at runtime. Keep rendering, input capture, networking, and deterministic scoring outside the virtualized hot path.

**Gate:** Reference and protected implementations agree across the test corpus and randomized cases; malformed programs are rejected; performance is within budget; analysis experiments show an improvement over the simpler native baseline.

### 6.4 Staged encryption and decryption

Treat this as a coordinated loading/lifetime design. Merely scattering pieces of one key across functions is obfuscation, not a new cryptographic guarantee.

| Stage | Responsibility | Security boundary and test |
|---|---|---|
| Build/package | Encrypt selected PCK resources; separately encrypt protected bytecode modules; produce a signed manifest of versions and hashes | Confirm coverage of actual exported files, including DLLs/resources outside PCK. Signing private keys stay in build infrastructure. |
| Bootstrap | Verify signed manifest, expected publisher/build, dependencies, and module format before loading | Test modified, truncated, missing, wrong-build, and rollback artifacts. Local verification can still be patched. |
| Authenticated session | Receive short-lived ranked authorization and, if the experiment warrants it, session-scoped module/key material | Bind to match/build/version and expiry. Availability and reconnect behavior must be specified. Delivered keys are extractable by that endpoint. |
| Module activation | Authenticate and decrypt only the next required protected module into a controlled buffer | Use a standard authenticated-encryption construction, unique nonces per key, and authenticated module/version context. Reject failed authentication before interpretation. |
| Runtime use | Investigate short-lived block/window decoding and bounded runtime re-encoding | Measure whether it improves analysis resistance over full-module loading; do not create stalls or unsafe executable-memory behavior. |
| Teardown | Release or best-effort clear transient plaintext/key buffers and invalidate session state | Account for copies, crash dumps, managed memory, and native buffers; do not claim guaranteed erasure on a controlled host. |

For custom module envelopes, use a vetted AEAD implementation such as AES-GCM, with nonce/key handling reviewed independently. This is distinct from Godot's built-in PCK encryption format; do not describe PCK encryption as our authenticated envelope. [Microsoft AesGcm][R9], [Godot PCK encryption][G4]

Multiple stages reduce bulk exposure and create different failure checks. They do not stop a debugger from observing material when it is needed. Capture at each stage is part of the evaluation. Never place a backend signing private key or a seed for future ranked targets behind this scheme and call it secret.

### 6.5 Dynamic polymorphism and diversification

“Polymorphism” here means equivalent protected implementations that vary in representation or execution; it is separate from ordinary C# virtual-method polymorphism.

**A. Build-time diversity — first experiment**

Generate a controlled family of instruction mappings, interpreter layouts, and equivalent implementations. Each release has a versioned recipe and private diversification seed. Validate every generated artifact before signing it. Keep game/protocol semantics unchanged.

**B. Runtime diversity — planned research**

Select among pre-generated, tested equivalent handlers or execution paths at session/module boundaries. Experiment with bounded changes to bytecode representation as interpreted data. Log build/variant identity privately for reproducing failures. Begin with a small number of variants; prove value before multiplying the support matrix.

**C. Native self-modifying code — later experiment**

Continuously regenerating or rewriting executable code is a distinct and higher-cost option. Tigress documents this family of transformations; Windows also exposes policies that prohibit dynamic code generation/modification. Assess compatibility with .NET JIT/AOT, executable-memory protections, crash tooling, security products, and distribution requirements before implementation. Never assume a global “no dynamic code” policy works in a JIT-based Godot process. [Tigress JitDynamic][R4], [Windows dynamic-code policy][R10], [NativeAOT constraints][R2]

Compare A, B, and C against the same unprotected and fixed-VM baselines. Keep only additions with demonstrated benefit. A changing byte pattern alone is not success if the same analysis script or boundary patch still works.

### 6.6 Protection build pipeline and evaluation

Proposed pipeline:

```text
Source + pinned toolchain
  -> managed/native compilation and selected obfuscation/AOT
  -> restricted-routine compilation to custom bytecode
  -> verified diversification and module encryption
  -> custom Godot export and output inventory
  -> compatibility/correctness/performance checks
  -> sign final binaries and final package manifest
  -> staged release, monitoring, and rollback
```

Account for signing order: sign final executables/libraries, then hash final artifacts into a signed manifest. Do not modify signed binaries afterward. PCK/module keys, signing keys, server credentials, and session keys have different roles and lifetimes.

Maintain an ordinary development build, an internal protected test build with private diagnostic support, and a release-equivalent protected build. Test the last one adversarially; debugging conveniences can change behavior. Archive source/toolchain revisions, recipes, symbol maps, and pre-sign hashes to reproduce a diversified build without claiming timestamped signatures are byte-for-byte deterministic.

Evaluate:

- Time to locate and understand a chosen routine.
- Time to obtain a useful decrypted module or runtime trace.
- Time to patch a decision/host-call boundary and whether evidence survives.
- Reuse of analysis across diversified builds.
- Runtime, startup, memory, binary-size, and patch-size costs.
- Maintenance effort per engine/runtime update.

Use independent fresh targets or reviewers when practical to reduce learning bias. Report the attacker's starting knowledge, tools, time cap, failures, and successful shortcuts. “No bypass found in the time box” is not proof that no bypass exists. Symbolic deobfuscation is a real comparison point, especially for small integrity/hash-like routines. [Quarkslab research][R5]

## 7. Client-side anti-cheat program

### 7.1 Initial deployment model

Build a modular **user-mode** component scoped to the game process. It observes integrity and input context and reports evidence over the authenticated session. The server correlates those observations with its own timeline.

Keep the project runnable during development without protected ranked admission. In production, protection initialization failure should offer repair/retry or practice mode, not silently accept an unprotected ranked result. Distinguish operational failures from cheating.

A separate process is an option for reliability, but a same-user helper is not a new hardware trust boundary. A custom kernel driver is not part of the initial deliverable: it adds privileged code, signing/deployment, OS compatibility, and ongoing security maintenance. Revisit that scope only after user-mode gaps are measured and vendor options assessed.

### 7.2 Detection capabilities and their boundaries

| Area | Initial observations | Interpretation |
|---|---|---|
| Files and packages | Signed-manifest/version/hash checks for shipped assets, DLLs, and protected modules | Detect corruption or known modifications when the checker executes honestly. |
| Loaded modules | Inventory code loaded into our process; compare expected identities, signatures, and versions | Unexpected does not automatically mean malicious; overlays and accessibility tools need compatibility testing. |
| Native code integrity | Check selected stable executable regions against relocation-aware expected state | Normalize loader effects; avoid hashing arbitrary mutable runtime memory as immutable code. |
| Managed runtime | Assembly identities and expected deployment metadata; known policy violations | JIT/tiered compilation and legitimate generated code complicate code-page checks. |
| Hooks/patches | Record unexpected changes at selected protected boundaries | Coverage is limited; an attacker may patch the observer or a different boundary. |
| Protected state | Check meaningful local invariants and module/version consistency | Client score encryption or duplicate values cannot make local scores authoritative. |
| Input | In-game motion/click timing, sampling gaps, focus state, and optional platform injection flags | Input origin is not reliably provable from these alone. |
| Runtime instrumentation | Limited debugger/instrumentation indicators in protected ranked builds | Treat as contextual evidence; developer tools and legitimate software can overlap. |
| Liveness | Session-bound sequence/challenge responses and bounded heartbeats | Missing messages may be network/failure events; valid replies can be synthesized by a compromised client. |

Integrity scanning must be incremental and budgeted. Do not poll entire process memory every frame or block the mouse callback on disk/network work.

For a Windows-specific experiment, `MSLLHOOKSTRUCT` exposes injected-input flags. They can describe a particular event path; their absence is not a guarantee of human input, and legitimate assistive software can generate synthetic events. Use a small native bridge only if the additional signal proves useful. [Microsoft mouse-hook structure][A4]

### 7.3 Evidence, privacy, and response

- Version evidence schemas and record match/build/variant, sequence, server receipt time, check type, and a compact result.
- Separate server-observed facts from client claims. Authentication prevents some interception/replay; it does not make a compromised reporter truthful.
- Collect only game-relevant input during the relevant session. Avoid global keystroke logging, unrelated file collection, arbitrary screenshots, or inspection of unrelated processes.
- Minimize module metadata and personal paths; define retention, access controls, and a deletion policy before public telemetry collection.
- Test common overlays, capture tools, antivirus, high-polling mice, accessibility tools, and supported Windows configurations.
- Reject impossible gameplay immediately. Treat failed health checks as ranked admission/session eligibility issues with a diagnostic reason.
- Send uncertain behavior or integrity patterns for review. Do not permanently ban based on one heuristic, a missing heartbeat, injected-input flag, or debugger signal.
- Preserve evidence, support appeals, version enforcement policies, and provide a server-controlled rollback/observation-only mode.

### 7.4 Build versus buy

Compare the custom component with a vendor integration after the first end-to-end ranked prototype. The comparison should cover supported gameplay model, C#/native integration, platform/virtualization constraints, installer behavior, deployment/update requirements, privacy, operating costs, support, and measured detection coverage.

Epic is a research candidate, not a selected dependency. Its documented dedicated-server mode requires both client and server integration with matched session lifecycles; its offline/solo limitations must be resolved for this product. No “install SDK and get complete anti-cheat” assumption. [Epic Anti-Cheat Interfaces][A3], [Epic integration lifecycle][A5]

## 8. Behavioral detection and investigation

Replace 3D view-direction/angular features from v0.1 with 2D measures:

- Cursor position, speed, acceleration, path curvature, overshoot, corrections, and click timing in logical coordinates.
- Target-relative distance, acquisition latency, tracking error, and motion transitions.
- Accuracy and performance by radius, speed, path length, and difficulty.
- Repeated timing patterns and within/across-session consistency.
- Frame rate, input sample rate, display/input-mode context, packet loss, RTT, and synchronization uncertainty.

Treat client motion traces and device claims as untrusted. Server-accepted shots, issued target events, and receipt timing are stronger observations, but even they do not prove the player is human. A 2D pixel-recognition bot may require no game-code reverse engineering.

Start with explainable rules and statistical baselines. Develop supervised/time-series models only after collecting consented legitimate sessions, controlled automation examples, and reviewed labels. Separate players and later time periods between training and evaluation to avoid leakage.

Measure precision/recall, false positives per legitimate session/player, confidence intervals, and performance across skill/device/network groups. A low-base-rate problem can produce many false accusations even with an apparently good aggregate accuracy number.

The review dashboard should show replay, server decisions, client evidence provenance, feature summaries, model/policy versions, and uncertainty. Run new models in observation-only mode before enforcement. Human review or independently corroborated evidence is required before serious sanctions.

## 9. Roadmap, effort, and decision gates

Estimates below are **rough full-time person-weeks for an experienced developer**, not calendar promises. Learning Godot, C++, compiler construction, and anti-cheat concurrently can increase them substantially. No fixed team size or deadline has been assumed.

| Workstream | Initial effort range | Deliverable and exit gate |
|---|---:|---|
| P0 — Foundation and feasibility | 1–2 | Pin tools, export a C# scene, record threat model, native/AOT feasibility notes, and benchmark method. |
| P1 — Playable 2D vertical slice | 2–4 | Static/moving click modes, 60-second practice rounds, HUD/results, deterministic local core, resolution/input checks. |
| P2 — Authoritative ranked foundation | 5–8 | Live match lifecycle, server validation, authenticated encrypted transport, replay, persistent official results. |
| P3 — Protection runtime research | 16–30+ | Native boundary, custom .NET templates, staged loader, custom VM, diversity experiments, documented resistance/cost comparison. |
| P4 — Client anti-cheat | 6–10 | Budgeted integrity/input evidence, session integration, compatibility corpus, backend correlation. |
| P5 — Detection and review | 4–6 | Telemetry pipeline, statistical baseline, review dashboard, evaluation split; ML only if data warrants it. |
| P6 — Integrated validation/release | 3–5 | Release-equivalent test matrix, update/rollback drill, replay audit, performance and false-positive report. |

The arithmetic is approximately **37–65+ person-weeks** before contingency; full custom-engine development or native self-mutation can extend this. Shared infrastructure may reduce duplicated effort after re-estimation. Parallel work reduces calendar time only when staffing and dependencies allow it. Advanced protection remains the largest research allocation, with ongoing upkeep after the prototype.

### 9.1 Ordering and dependencies

- Start P0 and P1 immediately. Alongside P1, run time-boxed P3 spikes on export contents, a native bridge, custom templates, and AOT.
- Begin P2 as soon as the pure simulation core exists. Do not wait for the VM before defining server trust boundaries.
- Start P4 evidence collection against the playable client while P3 matures its protection.
- Add staged decryption in successive P3 milestones, not in one final patch.
- Collect appropriate data during closed testing; start P5 rule-based review before committing to ML.
- Run adversarial and compatibility checks throughout; P6 verifies the integrated release rather than introducing testing for the first time.

### 9.2 Protection milestones

| Milestone | Scope | Decision to make |
|---|---|---|
| R0 — Baseline | Inventory managed/native/PCK exports; measure inspection and patching on our own build | Which routines actually need protection, and is AOT compatible? |
| R1 — Native boundary and distribution | C ABI bridge, custom .NET templates, manifest/signing design, PCK coverage | Is a small extension/library enough, or is an engine module justified? |
| R2 — VM and module loader | Restricted compiler, validated interpreter, encrypted/signed module envelopes | Is the implementation correct, bounded, and harder to analyze than native-only? |
| R3 — Multi-stage lifetime and variation | Session-gated loading, bounded decoding, build diversity, runtime variants | Do stages/variants add measurable benefit without stalls or diagnosis failures? |
| R4 — Integrated hardening | Client-check integration, update/rollback, independent analysis, compatibility soak | Which protections deserve release inclusion, and which remain experiments? |
| R5 — Optional deeper engine/self-mutation | Engine internals or native executable-code mutation | Does evidence justify the extra maintenance and platform risk? |

**Prototype completion levels:** A playable/server-authoritative alpha can exist before R3–R4. A protected research prototype requires the VM, staged-loading, runtime-variation experiments, and published internal evaluation results. A ranked public release also requires the operational/performance/false-positive gates below. Completion is not defined as “no cheat can work.”

## 10. Validation and provisional acceptance budgets

### 10.1 Test matrix

| Test family | Representative cases | Expected result/evidence |
|---|---|---|
| Game correctness | Target expiry boundaries, overlap, repeat clicks, zero shots, pause/focus, restart | Stable versioned behavior; no undefined scoring. |
| Display/input | 720p/1080p/1440p/4K, ultrawide letterboxing, DPI scaling, resize, high polling rates | Same logical hit geometry; no lost/duplicated clicks or menu click-through. |
| Protocol abuse | Duplicate/reordered/replayed actions, stale session, forged results, oversized messages, nonfinite coordinates | Rejected or bounded without official-score corruption or server instability. |
| Time/network | Altered client clock, early/late shots, lag spikes, loss, reconnect, server hitch | Compensation bounds enforced; no exploitable rewind/round extension. |
| Replay | Cross-build fixtures, supported server OS/architecture matrix, recorded boundary events | Identical authoritative outcomes for a pinned rules/simulation version. |
| Package/runtime tampering | Modified DLL/PCK/VM blob, wrong module version, missing component, representative patches | Detection/admission behavior documented, including successful bypasses. |
| Protection analysis | Static decompilation, decrypted-material capture, dynamic tracing, cross-build comparison | Measured effort and limits for each layer; not a binary “secure” label. |
| Automation | Scripted clicks, tracking, trigger timing, imperfect/humanized examples, external vision/input model | Measure coverage and blind spots; valid automation may pass server rules. |
| Compatibility | Overlays, recording, assistive input, supported security products and Windows settings | False positives and failures triaged before enforcement. |
| Operations | Backend outage, expired token, dropped telemetry, corrupt update, rollback, duplicate finalization | Recoverable client state; bounded failure; no accidental ranked acceptance. |

Use our own laboratory client/server builds and synthetic fixtures. Keep automation fixtures separate from distribution builds.

### 10.2 Initial performance and quality targets

These numbers are starting budgets to revise after P0 measurements on a named reference PC:

- Target 144 FPS presentation, approximately 6.94 ms per frame, with input latency measured separately.
- Begin with a 120 Hz authoritative simulation, approximately 8.33 ms per tick. Benchmark 60/120/240 Hz and choose based on scoring precision, fairness, and server cost.
- Aim for no more than a 5% increase in matched-run P99 frame time from enabled protection and no more than 0.5 ms P99 main-thread protection work per frame. Meeting the overhead target does not excuse missing the absolute frame budget.
- Target no more than 1 second additional protection initialization and 50 MB additional resident memory. Record VM/protection binary-size and update-size changes as well.
- Cap protection telemetry, initially at 10 KB/s average per active player excluding gameplay traffic; batch and bound spikes. Do not queue indefinitely during outages.
- The deterministic acceptance corpus must have zero mismatched authoritative outcomes.
- VM/reference differential tests must have zero known mismatches; malformed bytecode must not escape its bounded interpreter.
- Measure client-detection coverage per scenario and behavioral false positives with sample size/confidence intervals. Do not invent a reliable detection-rate promise before data exists.
- Initial operational target: fewer than 0.1% of legitimate sessions incorrectly excluded from ranked because of protection. Establish the sample needed to evaluate it; a small clean test set is insufficient.
- No automatic permanent bans from the prototype's uncalibrated behavioral or environment heuristics.

**Release gate:** A report records prevention, detection, missed attacks, analysis effort, overhead, compatibility failures, false positives, and unresolved risks. A protection that cannot meet correctness or player-experience requirements stays experimental.

## 11. Immediate implementation backlog

1. Initialize version control and record the selected Godot/.NET toolchain; the folder currently contains the plan rather than a game implementation.
2. Create one C# Godot scene with a target, event-driven click handling, hit/miss feedback, and an exported Windows build.
3. Extract logical-coordinate geometry and scoring into the pure C# simulation library.
4. Define versioned rules, input messages, match lifecycle, and replay fixtures before adding more content.
5. Establish two baseline builds and a reproducible performance/analysis experiment log.
6. Spike the native bridge and Godot NativeAOT export; document actual assembly contents, binding behavior, and limitations.
7. Build a custom .NET export template and prove PCK encryption coverage without assuming it protects everything else.
8. Draft the restricted VM language/interface and staged-loader threat model; select one small protection routine.
9. Implement a local headless authoritative round, then prove modified client score/hit claims cannot change its result.
10. Re-estimate P1–P4 using measured export, networking, and protection findings.

Open decisions for subsequent revisions: exact engine/SDK versions; absolute versus later relative input categories; ranked scoring equation; transport/compensation parameters; first virtualized routine; native library versus engine-module boundary; vendor suitability; data-retention period; reference hardware; and available staffing/time.

## 12. Research references

All sources below are first-party documentation, original research, or engineering accounts. Historical articles are marked; they explain techniques and are not guarantees about current tool versions or commercial effectiveness. Recheck version-sensitive claims when pinning dependencies.

| ID | Source | Why it matters |
|---|---|---|
| G1 | [Godot — C# basics][G1] | .NET editor/SDK setup, C# project workflow, naming and integration behavior. |
| G2 | [Godot — C#/.NET platform support][G2] | Desktop support and current documented export limitations. |
| G3 | [Godot — C# platform state in 4.2, January 2024][G3] | Historical desktop NativeAOT guidance; verify on the chosen release. |
| G4 | [Godot — Compiling with PCK encryption key][G4] | Custom templates, embedded key, encryption include filters. |
| G5 | [Godot — Your first 2D game][G5] | Foundational scenes, gameplay loop, and UI learning path. |
| G6 | [Godot — Using InputEvent][G6] | Input propagation and GUI-aware gameplay handling. |
| G7 | [Godot — Input][G7] | Accumulation behavior and input-system capabilities. |
| G8 | [Godot — Multiple resolutions][G8] | Logical resolution, scaling, and aspect-ratio handling. |
| G9 | [Godot — C# signals][G9] | Typed events, generated signal names, lifecycle handling. |
| G10 | [Godot — Exporting for dedicated servers][G10] | Headless execution and server export/resource choices. |
| G11 | [Godot — High-level multiplayer][G11] | RPC authority, sender identity, reliability/channels. |
| G12 | [Godot — ENetConnection][G12] | ENet/DTLS support and required setup order. |
| G13 | [Godot — What is GDExtension?][G13] | Native-library extension boundary. |
| G14 | [Godot — Compiling with .NET][G14] | Custom engine .NET module, glue, managed build artifacts. |
| R1 | [ILSpy project][R1] | Managed and ReadyToRun inspection capabilities. |
| R2 | [Microsoft — Native AOT deployment][R2] | Native compilation and dynamic-loading/reflection limitations. |
| R3 | [Tigress — Virtualize][R3] | Specialized bytecode/interpreters and diversity techniques. |
| R4 | [Tigress — JitDynamic][R4] | Runtime code mutation and granular encoding research. |
| R5 | [Quarkslab — Symbolic Deobfuscation, DIMVA 2018][R5] | Original research on recovering virtualized hash-like routines; scoped results, not a universal break. |
| R6 | [Schloegel et al. — Loki, USENIX Security 2022][R6] | Combined obfuscation and evaluation against automated analysis. |
| R7 | [Microsoft — Cryptography Tools / Code Signing][R7] | Publisher authenticity and signed-file integrity. |
| R8 | [Microsoft — Control Flow Guard][R8] | Native exploit-mitigation purpose and boundaries. |
| R9 | [Microsoft — AesGcm][R9] | Standard library support for authenticated module envelopes. |
| R10 | [Microsoft — Dynamic code mitigation policy][R10] | Restrictions relevant to JIT and self-modifying-code experiments. |
| A1 | [Riot — VALORANT Fog of War, 2020][A1] | Information minimization as cheat prevention. |
| A2 | [Riot — Approach to Anti-Cheat, 2018][A2] | Historical client protection and layered prevention/detection engineering. |
| A3 | [Epic — Anti-Cheat Interfaces][A3] | Product prerequisites, client/server model, offline/solo limitations. |
| A4 | [Microsoft — MSLLHOOKSTRUCT][A4] | What Windows injected-mouse-event flags actually report. |
| A5 | [Epic — Using the Anti-Cheat Interfaces][A5] | Session lifecycle, callbacks, failures, and operational handling. |

[G1]: https://docs.godotengine.org/en/stable/tutorials/scripting/c_sharp/c_sharp_basics.html
[G2]: https://docs.godotengine.org/en/stable/tutorials/scripting/c_sharp/index.html
[G3]: https://godotengine.org/article/platform-state-in-csharp-for-godot-4-2/
[G4]: https://docs.godotengine.org/en/stable/engine_details/development/compiling/compiling_with_script_encryption_key.html
[G5]: https://docs.godotengine.org/en/stable/getting_started/first_2d_game/index.html
[G6]: https://docs.godotengine.org/en/stable/tutorials/inputs/inputevent.html
[G7]: https://docs.godotengine.org/en/stable/classes/class_input.html
[G8]: https://docs.godotengine.org/en/stable/tutorials/rendering/multiple_resolutions.html
[G9]: https://docs.godotengine.org/en/stable/tutorials/scripting/c_sharp/c_sharp_signals.html
[G10]: https://docs.godotengine.org/en/stable/tutorials/export/exporting_for_dedicated_servers.html
[G11]: https://docs.godotengine.org/en/stable/tutorials/networking/high_level_multiplayer.html
[G12]: https://docs.godotengine.org/en/stable/classes/class_enetconnection.html
[G13]: https://docs.godotengine.org/en/stable/engine_details/engine_api/gdextension/what_is_gdextension.html
[G14]: https://docs.godotengine.org/en/stable/engine_details/development/compiling/compiling_with_dotnet.html
[R1]: https://github.com/icsharpcode/ILSpy
[R2]: https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/
[R3]: https://tigress.wtf/virtualize.html
[R4]: https://tigress.wtf/jitDynamic.html
[R5]: https://blog.quarkslab.com/symbolic-deobfuscation-from-virtualized-code-back-to-the-original-dimva-2018.html
[R6]: https://www.usenix.org/conference/usenixsecurity22/presentation/schloegel
[R7]: https://learn.microsoft.com/en-us/windows/win32/seccrypto/cryptography-tools
[R8]: https://learn.microsoft.com/en-us/windows/win32/secbp/control-flow-guard
[R9]: https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.aesgcm
[R10]: https://learn.microsoft.com/en-us/windows/win32/api/winnt/ns-winnt-process_mitigation_dynamic_code_policy
[A1]: https://www.riotgames.com/en/news/demolishing-wallhacks-valorants-fog-war
[A2]: https://www.riotgames.com/en/news/riots-approach-anti-cheat
[A3]: https://dev.epicgames.com/docs/epic-online-services/trust-and-safety/anti-cheat-interfaces/anti-cheat-interfaces
[A4]: https://learn.microsoft.com/en-us/windows/win32/api/winuser/ns-winuser-msllhookstruct
[A5]: https://dev.epicgames.com/docs/epic-online-services/trust-and-safety/anti-cheat-interfaces/using-anti-cheat
