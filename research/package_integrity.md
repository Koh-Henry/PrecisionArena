# Step 2 · Signed packages and native repair policy

**Windows x64 research candidate · Accepted by the owner 2026-12-26**

[Phase 3 design](../docs/superpowers/specs/2026-12-25-phase3-protection-design.md#step-2--package-integrity-and-the-native-baseline) · [Build and recovery commands](../tools/playtest/README.md#signed-research-packages) · [R1 summary](r1_summary.md)

**Recommendation.** Keep this implementation as the native control for the Step 3 comparison. The ordinary release remains the default. The checks found package differences and preserved practice and Ranked behavior in the tests below. This experiment measures correctness. It gives no estimate of the effort needed to change a client and no basis for trusting a player's claim.

## Build identity and signing

The [research runner](../tools/package_integrity.ps1) creates a new in-memory ECDSA P-256 key for one clean NativeAOT export. A separate build per package kind costs another native publish but pins the destination independently of the background check. Only the public SPKI, build ID, package kind and endpoint digest enter the generated client source. The private key stays in the original PowerShell process. The captured export, build record, native linker inputs, symbols and tested policy stay in the private baseline. These trials did not use Authenticode. Any binary signing must finish before preserving those bytes.

The [manifest](../shared/ClientCore/Protection/PackageManifest.cs) uses ASCII, LF and a final newline. Its header identifies PrecisionArena, win-x64, format 1, build, kind, policy 1, ABI 1 and the lowercase SHA-256 of the SPKI. Each following row contains a fixed relative path, decimal byte length and lowercase SHA-256, in ordinal path order. Fields use a vertical bar. The detached 64-byte signature uses [ECDSA with SHA-256 and P1363 encoding](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.ecdsa.verifydata?view=net-10.0). Re-inventorying identical staged files and identity gives byte-identical manifest input. A fresh export changes the identity and key. Signatures and ZIPs need not be byte-identical.

All seven offline files are covered, including the executable, game library, pack, policy, launcher, guide and third-party notices. Ranked adds the pinned Steam DLL, App ID 480 and final configuration. Only `package.manifest` and `package.sig` sit outside the inventory. The [archive checker](../tools/DevTools/Exports/RankedPackage.cs) separately compares the original three game files with the preserved ZIP, checks the policy against its build digest, and requires the expected build, kind and Ranked endpoint. The packager checks the finished archive and menu startup before publishing the ZIP and its checksum.

## Runtime and recovery

- [PackageSession](../shared/ClientCore/Protection/PackageSession.cs) runs once on a worker. It stops accepting results on timeout (10 seconds) or shutdown. Cancellation is cooperative between reads. An OS read already blocked may return later. The practice hooks do no work.
- The [inspection](../shared/ClientCore/Protection/PackageInspection.cs) verifies the signature on at most 4 KiB before interpreting any rows. It compares the names to the exact expected list and opens only those predefined paths. Limits are 128 MiB for the engine, 64 MiB each for the PCK and client, 4 KiB for config, three bytes for the App ID and 4 MiB per remaining file, with a 256 MiB total ceiling. Only the root and game library directory are checked for additional executable names, with up to 256 directory entries each. No recursive search, History scan or upload occurs.
- The [Windows reader](../shared/ClientCore/Protection/PackageDirectory.cs) checks directory and file handles for reparse points. The [loader](../shared/ClientCore/Protection/NativePolicy.cs) uses the absolute policy path and restricts dependency search to System32. The policy file stays open without write or delete sharing from hashing through unload. The client skips the recommendation when verification or loading fails. The native code receives only three observation codes and a versioned output buffer.
- The bootstrap selects the strongest observation per group in the order missing, wrong version, changed, unreadable. A verified discrepancy takes precedence over an unreadable file. An unauthenticated manifest yields `check_unavailable`. The [native policy](../native/policy/pa_policy.cpp) chooses the first affected group in core, Ranked, protection order. The claim and generic warning remain under managed control. Only a local action code is logged alongside coarse status. The main menu appends a warning once and retains existing save errors.
- [RankedCoordinator](../shared/ClientCore/Ranked/RankedCoordinator.cs) freezes the current claim when opening Ranked. Before Steam starts, [ReadPinned](../shared/ClientCore/Ranked/RankedConfig.cs) validates the parsed build ID and the digest of host, port and pin against the compiled selection. The existing connection still verifies the certificate. A changed endpoint prevents sign-in. A warning alone has no effect on eligibility, score or ordering. Wire v3, database, replay and History formats are unchanged.

## Evidence

| Check | Observed outcome |
| --- | --- |
| [Policy comparison](../tests/NativePolicy.Tests/policy_test.cpp) | MSVC x64 `/MT`, only KERNEL32.dll listed by dumpbin. All 216 vectors matched. Rejected unsupported ABI, invalid values, null and short output. |
| [Windows loader](../tools/test_policy.ps1) | Rejected a different ABI and handled an explicit error. Changed Ranked and core files selected the appropriate action. A missing core file took precedence. A junction yielded unavailable. Restoring the original directory recovered a match. |
| [Client](../tests/ClientCore.Tests/PackageIntegrityTests.cs) and [ZIP](../tests/DevTools.Tests/SignedPackageTests.cs) | Wrong signer, altered bytes, mismatched build, unsupported versions, unsafe or duplicate names, invalid sizes, locked files, extra executables, changed DLL and PCK, policy and SDK digest mismatches, endpoint changes, timeout and late completion covered. |
| [Packaged game](../tools/test_integrity_package.ps1) | All three profiles launched from an unrelated directory with existing History. Bad signatures gave `check_unavailable`. Removed or changed policies gave `files_changed` with no recommendation. Changed notices selected ExtractGame and changed Ranked configs selected RestoreRanked. Restoring all files recovered a match. Forced rebuilds with another key failed and preserved the previous ZIP hashes. |
| [Godot smoke](../client/diagnostics/SmokeTest.Practice.cs) | A change during play appeared once on returning to the menu. Another practice round started. A delayed failure preserved a save warning. |
| [Ranked replay](../tests/Ranked.Tests/RankedAuditTests.cs) and [storage](../tests/Server.Tests/StoredRoundTests.cs) | Identical deterministic rounds for all five claims and an unknown value differed only in the claim. An asserted match had no advantage. Ties retained insertion order and all six records passed audit. |
| [Full round](../tests/Ranked.IntegrationTests/RankedGameTests.cs) | The loopback test identity completed a channel round with `check_unavailable`, received an official result after commit, recovered its best after host restart and passed audit. The database contained the original claim. |
| Regression suite | Windows 1,988 passed, two skipped across eight suites. WSL Linux 1,847 passed, two skipped across seven suites. Godot smoke, default package rehearsal and network-gate compilation passed. |

### Preserved builds

Each row identifies the exact clean export. The hosted rehearsal used the reserved name `arena.example.test` without a remote login. Offline and Ranked archives remained local. The hashes cover the final ZIP including its signature.

| Kind | Build ID | ZIP bytes | SHA-256 |
| --- | --- | ---: | --- |
| Offline | `20261226T091522Z-baae397` | 50,671,720 | `61f35908e4cb934e286efbd38ed6452788ce51430aaf30669737e221968d38d6` |
| Loopback | `20261226T090400Z-247ce96` | 50,826,032 | `633c73bf9e0ec089d203d75cb8cce840d27f106294e2a4da6c473a18d82172e1` |
| Hosted rehearsal | `20261226T090607Z-1993673` | 50,826,195 | `31c3acfb4d8caf25b055598e956d8a2706f9dbb0d91f1f91f4c0a69d82acbd65` |

The table uses the final offline rebuild. The three revisions have identical client, shared library and native policy sources. Ordinary `20261226T090916Z-fae4280` and AOT-only `20261226T091012Z-fae4280` exports both reported `none` after the signed builds. Local logs are under `artifacts/spikes/step2/` and the preserved inputs under `artifacts/baselines/<buildId>/`.

## Limits and next decision

The checker cannot vouch for code already running, an entire replaced installation or the freshness of an older valid package. A process crash inside native code is fatal. A missing engine or unreadable game pack can prevent the menu from appearing. Use the independently supplied checksum and re-extract a complete known-good package into an empty folder. Preserve the player's data and server database. Never mix individual files across builds.

These keys are disposable. Recovery of a lost test signer means producing a new export. Before production signing, the owner must designate custody outside Git and CI, test a separately secured backup against a known manifest, agree on rotation and replacement, and keep production keys separate from all test, TLS, Steam and round secrets. On suspected compromise, stop distribution and deliver a new trust anchor through a separately verified release.

The signed game was tested headlessly. The full Ranked integration used test identity verification. No new live Steam or remote hosted acceptance is claimed. The [Step 1B performance and withdrawal findings](nativeaot_client.md#remaining-checks) remain open. Step 3 still needs a matched workload and comparison on one source revision before any release or VM recommendation.
