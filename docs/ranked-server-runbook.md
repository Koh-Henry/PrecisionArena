# Ranked server runbook

This guide covers one privately shared Ranked Chaos build and one owner-operated Ubuntu host. Rental, installation, deployment and distribution each need separate owner approval. The local checks below require none of those actions. Never forward a home port, migrate a local board or upload a development certificate.

Use the [Live Steam acceptance checklist](phase_2_test_checklist.md#live-steam-acceptance) to record local checks and the later internet session separately. Keep the same preserved build ID across the release rehearsals and the [hosted package](../tools/playtest/README.md#hosted-ranked-playtest).

## Match the Windows export and Linux publish

From a clean checkout on Windows, follow the [toolchain manifest](toolchain-manifest.md). Use PowerShell 7, the pinned .NET SDK and Godot editor, and set `PRECISION_ARENA_STEAMWORKS` to the Steamworks SDK 1.65 `redistributable_bin` directory. Stop on any nonzero exit.

~~~powershell
dotnet restore PrecisionArena.sln --locked-mode
pwsh tools/export_windows.ps1 -Configuration Release -Preserve
$build = (Get-Content artifacts/windows-x64-release.build-info.json -Raw | ConvertFrom-Json).buildId
pwsh tools/test_ranked_deploy.ps1 -BuildId $build
pwsh tools/deploy_ranked.ps1 -BuildId $build -PublishOnly
Get-FileHash "artifacts/ranked-server/$build/release.json" -Algorithm SHA256
~~~

Both scripts use real local `linux-x64` self-contained publishes. The rehearsal changes copies in a disposable Git checkout and simulates SSH and copy commands, including host-key and transfer failures. Expect `DEPLOY TEST PASS` and `PUBLISH PASS`. The publish checks the preserved release report, zip SHA-256, full commit against clean HEAD, SDK and Valve natives. Its isolated restore leaves tracked lock files alone. A second publish must reproduce the same bytes. Preserve and investigate a conflict. Never replace a release under the same ID.

The release directory `artifacts/ranked-server/<buildId>/` contains only `release.json` and `payload/`. The JSON has `buildId`, full `commit` and `files`, an array of `{path, sha256}` pairs. Each path is one regular filename relative to `payload/`. Digests are lowercase SHA-256. Compare the manifest's own SHA-256 against the local value separately, then verify every entry and reject extra files or links. The payload includes `libsteam_api.so`, the .NET runtime, SQLite and the server. Keep `steam_api64.dll`, `steamclient.so`, operator configuration, credentials, databases and logs out of it.

On Ubuntu, set `build` to that ID in Bash, then run from the checkout. This takes the directory containing the manifest. It uses Python 3, coreutils and `systemd-analyze`, copies the binary to private temporary storage, verifies the staged unit and runs the host with a missing test certificate. Expect `SERVICE TEST PASS`. It never installs or starts a system service or signs in to Steam.

~~~bash
bash tools/ranked-host/test-service.sh "artifacts/ranked-server/$build"
bash tools/ranked-host/test-release.sh
~~~

The second command uses disposable uploads, a fake service and scripted operator answers. Expect `RELEASE TEST PASS`. It exercises failed activation and rollback without contacting a host or changing a service.

## Decide whether to provision

- Confirm that **both players** can reach IPv4 services from the actual networks they will play on. Check that each network permits outbound TCP and UDP 7443. If either cannot use IPv4, pause before renting. Defer IPv6 and AAAA records until TCP and UDP admission both have IPv6 address policies.
- Ask the owner to choose a provider and nearby region after comparing latency from both networks and a current monthly quote. Target Ubuntu LTS x64, 1 vCPU, 1 GB RAM and $5–10/month including a stable public IPv4 address, disk, transfer and backup costs. Size storage for releases, SQLite, backups and at least 1 GiB free. Confirm a recovery console is available.
- After rental and installation approval, restrict SSH at the provider and host firewalls to the operator. Verify the SSH host key independently through the console. Use key authentication. Keep all public game ingress closed during setup. Allow DNS, time sync, trusted updates and outbound Steam connectivity, including TCP 443. See the [observed Steam traffic](decisions/0003-ranked-server-dotnet-round-channel.md). Do not open a Steam query port.
- Use direct IPv4 or a DNS A record. The destinations are WSS on TCP 7443 at `/ranked/v1` and DTLS on UDP 7443. The advertised UDP port must match. After setup restrict both to the operator for real pinned sign-in before any wider access.

## Prepare the host once

Use a dedicated `precisionarena` system user and group with a real home, no interactive login and no administrative access. Install the Ubuntu runtime dependencies for .NET 10 and Valve, including `lib32gcc-s1` for SteamCMD. Keep the OS patched. Use the operator account for release management. The service may read and execute releases but must not modify them or the `current` symlink.

| Path | Owner and use |
| --- | --- |
| `/opt/precisionarena/releases/<buildId>/` | Operator-controlled versioned `release.json` and `payload/` with service read access. Make the Linux apphost executable. |
| `/opt/precisionarena/current` | Operator-controlled symlink to the active `payload/` only. |
| `/var/lib/precisionarena/` | Service home, mode `0700`. Keep `ranked.sqlite`, lock and sidecars here across releases. |
| `/etc/precisionarena/` | `root:precisionarena`, mode `0750`. Private `ranked.env` is `root:root` mode `0600`. `ranked.pfx` and `steamclient.sha256` are `root:precisionarena` mode `0640`. |

Use a private backup directory outside releases. Keep journals, Steam logs and snapshots restricted. For every local [admin command](ranked-admin.md), run as `precisionarena` with `Ranked__DatabasePath=/var/lib/precisionarena/ranked.sqlite` unless inspecting an explicitly isolated copy.

### Steam runtime

Use a fresh directory under the service user's home. Follow the [tested SteamCMD setup](../research/steam_check.md#4-linux-the-game-server-under-wsl-ubuntu) as that user. Check the installer SHA-256 against the [manifest](toolchain-manifest.md#steamworks) **before** unpacking. Run `./steamcmd.sh +login anonymous +app_update 1007 validate +quit` and require success. Match the recorded build and digest of the downloaded `linux64/steamclient.so`. Stop for review if Valve supplies a different version.

Install that checked file as `/var/lib/precisionarena/.steam/sdk64/steamclient.so` with private directories and the service user's read access. No copy belongs in the working directory. Create `/etc/precisionarena/steamclient.sha256` with the following single line, using the manifest pin. Check it as the service user from the release directory with `sha256sum --check --strict /etc/precisionarena/steamclient.sha256`. Require `OK`. The service repeats the check before every start.

~~~text
1a99f39637a505ce2dbfec697dafa118c2d1b8df7dea1412557e2d5ad0a2c7d4  /var/lib/precisionarena/.steam/sdk64/steamclient.so
~~~

### Hosted key and private environment

Only on the **first installation**, create a dedicated self-signed ECDSA P-256 key on the host. Run this in a privileged Bash subshell after preparing the private configuration directory. It uses [OpenSSL](https://docs.openssl.org/3.0/man1/openssl-pkcs12/) and publishes the PFX without replacing an existing path. The empty export password relies on the host file permissions. Keep the private key, PFX and temporary files on the host.

~~~bash
(
  set -euo pipefail
  umask 077
  cd /etc/precisionarena
  [[ ! -e ranked.pfx && ! -L ranked.pfx ]]
  work=$(mktemp -d .key.XXXXXXXX)
  trap 'rm -rf -- "$work"' EXIT
  openssl req -x509 -newkey ec -pkeyopt ec_paramgen_curve:P-256 -noenc \
    -subj '/CN=PrecisionArena Ranked' -days 365 -sha256 \
    -keyout "$work/key.pem" -out "$work/cert.pem"
  openssl pkcs12 -export -inkey "$work/key.pem" -in "$work/cert.pem" \
    -passout pass: -out "$work/ranked.pfx"
  chown root:precisionarena "$work/ranked.pfx"
  chmod 0640 "$work/ranked.pfx"
  ln -T "$work/ranked.pfx" ranked.pfx
)
~~~

Extract the public pin from the installed PFX. Require 64 lowercase hexadecimal digits and protect the package configuration from edits. Only the SHA-256 of the DER SubjectPublicKeyInfo goes to the Windows packager. Check expiry before each session. Preserve the same key on upgrades. A new key requires a newly pinned client package and fresh validation before play.

~~~bash
set -o pipefail
openssl pkcs12 -in /etc/precisionarena/ranked.pfx -passin pass: -nokeys |
  openssl x509 -pubkey -noout | openssl pkey -pubin -outform DER |
  sha256sum | cut -d' ' -f1
~~~

Create `/etc/precisionarena/ranked.env` with just these network settings. The [unit](../tools/ranked-host/precisionarena.service) owns the service home, database and certificate paths, disk reserve, drain and existing-store requirement. [systemd](https://www.freedesktop.org/software/systemd/man/latest/systemd.exec.html#EnvironmentFile=) gives the file precedence over `Environment=`, so the unit checks every fixed value before startup, including case variants and both `__` and `:` configuration separators.

~~~text
Ranked__ListenAddress=0.0.0.0
Ranked__Port=7443
Ranked__ChannelPort=7443
Ranked__ChannelAdvertisedPort=7443
~~~

## Stage and approve a release

After installation approval, prepare the operator-owned directories and install the [release helper](../tools/ranked-host/release.sh) from the checked checkout on Ubuntu. Use the operator account with administrative access, separate from `precisionarena`. The helper uses Bash, Python 3, GNU coreutils, `flock`, `ss`, `sudo` and systemd.

~~~bash
sudo install -d -o "$USER" -g precisionarena -m 0750 /opt/precisionarena /opt/precisionarena/releases
sudo install -o root -g root -m 0755 tools/ranked-host/release.sh /opt/precisionarena/release.sh
~~~

After **deployment approval**, set `$target` to the operator's `user@host` or SSH configuration alias on Windows. Confirm the independently checked host key is in the OpenSSH known hosts file. Use a trusted SSH configuration and key. Repeat from the same clean checkout and preserved build used above.

~~~powershell
pwsh tools/deploy_ranked.ps1 -BuildId $build -Stage -SshTarget $target
~~~

Require exit zero and `STAGE PASS` with the matching ID and local manifest SHA-256. This rebuilds the checked payload, sends only the manifest and payload into a new private directory and verifies them before a rename. Staging never selects a release or touches systemd. Retry with the same ID only for identical bytes. Preserve conflicting releases for investigation. After a failed transfer, inspect the private `.upload.*` directory and remove only the abandoned upload after confirming the transfer finished.

**Approval is separate from staging.** Check the full source commit and test results for explicit Steam `OK` only, the existing-store guard, schema 1 and the same board. A matching wire version alone is insufficient. Keep one line per reviewed release in the operator's `/opt/precisionarena/approved` file (mode `0600`). Use the exact lowercase digest of the trusted **local** `release.json`. Never source this record from an upload. Retain the last compatible release and remove approvals when compatibility or trust changes. Avoid concurrent edits during a switch.

~~~text
<buildId> <64-digit-lowercase-sha256> steam-ok schema-1
~~~

Set `build` on the host and require `VERIFY PASS` before using the binaries. Verification checks the approval, executable, full manifest and every file again. It does not start the service.

~~~bash
cd /opt/precisionarena
./release.sh verify "$build"
~~~

## Initialize the hosted board exactly once

Only after deployment approval, use a **verified staged release** on a new host with the service stopped and ingress closed. Set `build` to its checked ID. Never run this procedure during an upgrade, reboot or recovery. If a database, lock, sidecar or previous installation exists, stop and investigate. Never remove them to pass this check.

~~~bash
sudo -u precisionarena -H bash -eu -c '
  umask 077
  [[ $1 =~ ^[0-9]{8}T[0-9]{6}Z-[0-9a-f]{7}$ ]]
  cd "/opt/precisionarena/releases/$1/payload"
  sha256sum --check --strict /etc/precisionarena/steamclient.sha256
  export Ranked__DatabasePath=/var/lib/precisionarena/ranked.sqlite
  export Ranked__CertificatePath=/etc/precisionarena/ranked.pfx
  export Ranked__ListenAddress=127.0.0.1
  if compgen -G "$Ranked__DatabasePath*" > /dev/null; then exit 1; fi
  Ranked__RequireExistingDatabase=false ./PrecisionArena.Server
  ./PrecisionArena.Server admin stats
  ./PrecisionArena.Server admin verify all
' bash "$build"
~~~

Check that both listeners are on loopback only and that the journal or console reports `Steam game server logged on`. Then stop gracefully with Ctrl+C and wait for exit. Require zero exit codes, all counts zero and `checked=0 failed=0`. If interrupted after storage creation, inspect the existing board with the guard enabled. Never repeat initialization on a possibly used host.

## Service lifecycle

Install the checked `precisionarena.service` under `/etc/systemd/system/` as root, then run `systemctl daemon-reload`. Use the separate activation procedure to select the release. Once `current` is in place, require `systemd-analyze verify /etc/systemd/system/precisionarena.service` to pass. After successful operator checks with no pending maintenance, run `systemctl enable precisionarena.service` and confirm `systemctl is-enabled precisionarena.service`. Enable boot startup only for a verified working release.

Keep one writer. `systemctl stop precisionarena.service` allows 120 seconds for the 70-second drain plus 15 seconds of shutdown margin. Confirm a clean exit before switching binaries. Leave at least 1 GiB free for active rounds. Below that reserve, new starts are refused. Monitor `journalctl -u precisionarena.service` privately. The unit restarts on failure with a ten-second delay and at most three starts per five minutes. A missing, empty or unrecognized store must stay offline. Investigate paths, disk, permissions, schema and backups before resetting a failed service. Never disable `Ranked__RequireExistingDatabase=true` or generate another key to fix startup.

## Activate or roll back

1. Install the checked service unit and reload systemd as above. On a fresh host complete the isolated initialization once. On upgrades first confirm the [backup service](#daily-backups) is installed, the protected off-host copy is current and no recovery or moderation is underway. Pause the backup timer and wait for running jobs to finish. Keep backups available for the manual pre-switch run.
2. Prepare the matching Windows package with the approved host (`$dns`) and the public pin (`$pin`). Run `pwsh tools/package_playtest.ps1 -BuildId $build -Ranked -Hosted -ServerHost $dns -ServerPort 7443 -ServerPin $pin`. Check its checksum and extract it locally. If the hosted key changes, recheck the pin on the host, rebuild the matching package for every release still in use and repeat sign-in. Preserve old archives privately before replacing a hosted package with `-Force`. Never bypass a pin failure.
3. Restrict TCP and UDP 7443 at both firewalls to the operator. Ensure existing players have finished. In a stable operator session with working sudo credentials for the duration, run the commands below. Type `restricted` only after confirming the rules. The helper uses noninteractive sudo and never changes firewall rules. After refreshing credentials, use the permission check below to confirm the operator can reset the start limit on the named unit for recovery. Stop if it fails.

~~~bash
cd /opt/precisionarena
sudo -v
sudo -n -l systemctl reset-failed precisionarena.service
./release.sh activate "$build"
~~~

The helper serializes changes and requires a successful backup when a release is selected. It waits for a clean stop, checks the process is gone and suspends boot startup before atomically switching `current`. It checks both IPv4 listeners belong to the service PID, the current invocation's latest Steam logon state is online and `admin stats` succeeds. Review the counts against the expected board.

4. While access is restricted, use the checked Windows package and a real Steam account to open Ranked. Require the lobby, expected personal summary and standings over the pinned connection. Type `signed-in` followed by a space and the requested build ID **only after success**. Both prompts allow 120 seconds each. The helper repeats its checks against the same invocation before recording `last-good`. Require `ACTIVATION PASS`, verify the service unit, enable and check boot startup, then set up or resume the backup timer. Keep game access restricted until the owner authorizes wider testing and distribution.

### Failed sign-in or interrupted activation

Keep both ports restricted. Enter a blank line on failed sign-in. Failure, EOF or a timeout causes a nonzero exit. The helper stops waiting for readiness if the candidate exits or changes invocation. It requires a successful stop and no remaining process. A pre-existing startup error can persist after exit, but a failed drain or stop timeout blocks recovery. The helper rechecks the last successful release against current approvals and hashes before attempting recovery. Only for this verified fallback or a confirmed manual rollback does it run `systemctl reset-failed precisionarena.service` to clear the shared three-start limit. A restored service still needs a real pinned sign-in before enabling boot or opening access. Without a healthy, compatible Steam OK release the service stays offline. A failed backup or unconfirmed stop prevents a switch. If service control fails, use the provider console to confirm the unit is stopped and boot startup disabled before continuing.

If the verified fallback also fails to start, the helper leaves its `current` link in place with boot disabled. Correct the cause before retrying. For manual recovery after a failed fallback or an interrupted switch, inspect `current`, `last-good` and `previous-good`. Use the last confirmed ID if the candidate was unconfirmed or the previous confirmed ID if a problem appeared after confirmation. Check its package and current pin, then repeat the same restrictions, backup and real sign-in checks.

~~~bash
cd /opt/precisionarena
./release.sh verify "$known_good"
sudo -v
./release.sh rollback "$known_good"
~~~

If a previously used host has lost its link, approvals or release files, stay offline and investigate before restoring the verified release layout. Never invent a success record, select a pre-OK build, rerun initialization or replace the database or key as part of rollback.

## Daily backups

After installation and deployment approval, use the same checked checkout as the service. Keep `/opt/precisionarena` operator-controlled. Install from the project root on Ubuntu. Use `flock` from util-linux and GNU coreutils. Check each exit code and stop on failure.

~~~bash
sudo install -d -o precisionarena -g precisionarena -m 0700 /var/backups/precisionarena
sudo install -o root -g precisionarena -m 0750 tools/ranked-host/backup.sh /opt/precisionarena/backup.sh
sudo install -o root -g root -m 0755 tools/ranked-host/pause-maintenance.sh /opt/precisionarena/pause-maintenance.sh
sudo install -o root -g root -m 0644 tools/ranked-host/precisionarena-backup.{service,timer} /etc/systemd/system/
sudo systemctl daemon-reload
sudo systemd-analyze verify /etc/systemd/system/precisionarena-backup.{service,timer}
sudo systemctl start precisionarena-backup.service
sudo journalctl -u precisionarena-backup.service -n 20
~~~

The [service](../tools/ranked-host/precisionarena-backup.service) sets its own absolute database path and existing-store guard. It runs as `precisionarena` without loading the network environment, key or Steam. Use the same `systemctl start` for manual copies. Require success and a new absolute snapshot path in the private journal. Complete the off-host check below and confirm no pending maintenance before enabling the [timer](../tools/ranked-host/precisionarena-backup.timer).

~~~bash
sudo systemctl enable --now precisionarena-backup.timer
systemctl list-timers --all precisionarena-backup.timer
~~~

Check daily for a successful run at 03:00 UTC or a catch-up after downtime. The [helper](../tools/ranked-host/backup.sh) takes a nonblocking directory lock for both manual and timed runs. It checks for 1 GiB of reserve beyond the estimated copy size. Investigate contention, disk warnings and failed units in the journal. Check free space, permissions, clock and the source board before trying again. Never delete live data to make room.

Only `admin backup` publishes a verified standalone file. Reserve `ranked-YYYYMMDDTHHMMSS.nnnnnnnnnZ.sqlite` in the private directory for these snapshots. Rotation keeps the newest 14 completed copies, including manual ones. A failed copy skips rotation. Leave any interrupted `.partial` files out of recovery. Investigate and remove them privately after confirming no job is active. A successful local backup alone grants no restore permission.

### Pause for moderation or erasure

Use this before [suspending restores](ranked-admin.md#protect-moderation-and-erasure-during-recovery). Pause deployments, manual backups and transfers. Wait for existing transfers. Record the output below privately off-host, separate from the restore list. Require each unit to be enabled or disabled and active or inactive. Resolve any failed or transitional state first.

~~~bash
systemctl show precisionarena.service precisionarena-backup.timer -p Id -p UnitFileState -p ActiveState
~~~

Keep that original record through interruptions. Refresh operator credentials and run the [pause helper](../tools/ranked-host/pause-maintenance.sh).

~~~bash
sudo -v
timeout --kill-after=5s 5m /opt/precisionarena/pause-maintenance.sh
~~~

Require exit zero and `MAINTENANCE PAUSE PASS`. The helper disables game startup at boot while leaving a running game available for moderation, disables and stops the persistent timer, verifies both disabled, then waits for the backup service to finish successfully. For erasure [preview first](ranked-admin.md#erase-a-player), run `sudo systemctl stop precisionarena.service`, confirm a clean drain and preview again. Leave both units disabled until the [restore suspension procedure](ranked-admin.md#protect-moderation-and-erasure-during-recovery) is complete.

On failure or a five-minute timeout, leave the restore list and board unchanged. Inspect the units and journal, let any running backup finish and retry the pause before proceeding. Do not re-enable units automatically. After a reboot or an uncertain change close ingress and stop any running game. Recheck the pause using the original record. Use the authoritative board to verify the decision and make a fresh manual backup with `sudo systemctl start precisionarena-backup.service`. Without a known-safe board or eligible snapshot, remain offline. Never reinitialize or use a suspended copy.

### Resume after moderation or erasure

First require the fresh off-host copy verified and read back as the only eligible snapshot, with all required erasure checks and removals complete. If the game was active and has stopped, restrict access, run `sudo systemctl start precisionarena.service` and repeat the [readiness and pinned sign-in checks](#activate-or-roll-back) before restoring boot or access. Leave a previously inactive game stopped.

Use `sudo systemctl enable` only for the units previously enabled. Run `sudo systemctl start precisionarena-backup.timer` only if the timer was active. A missed run can fire immediately. Repeat the state query above and compare with the original record. Investigate any mismatch before reopening access.

### Verify an off-host copy

1. For the first backup, each daily copy and every moderation change, retain a verified copy on separate operator-controlled encrypted storage. During moderation follow [restore suspension](ranked-admin.md#protect-moderation-and-erasure-during-recovery) first. Pause competing transfers and keep the selected file available until verified.
2. As the service user compute `sha256sum -- "$snapshot"` on the completed file. Transfer **only** that standalone file over a protected channel with an independently verified host key. Use the operator's access, a fresh private destination and a temporary name. Keep the service account free of remote credentials. Compare the off-host SHA-256 with the trusted original before publishing under the same ID without overwrite. Protect the expected digest separately alongside each copy.
3. Follow [the isolated restore rehearsal](ranked-admin.md#back-up-and-rehearse-a-restore) with the matching release. Copy back to a new empty directory with mode `0700` and verify the digest again. Require matching `admin stats` against the selected snapshot and `admin verify all` with exit zero and `failed=0`. Preserve the original snapshot. For erasure verify the player is absent from the isolated restore before removing it. Remove rehearsal copies after checking.
4. Record the verified ID in the protected off-host list. Only ordinary backups with no intervening or pending decision may be marked eligible directly. For a decision, complete retirement and any required erasure cleanup first. Never infer eligibility from a timestamp, filename, timer success or matching digest.

### Recover the hosted board

Restrict ingress. Disable the timer with `systemctl disable --now precisionarena-backup.timer`, wait for any running backup to finish and suspend manual runs. Stop and disable the game service during recovery, confirm a clean drain and prevent automatic restarts. Leave the existing-store guard enabled.

Select an explicitly eligible ID from the current off-host list. Resolve any ambiguity or pending decision before proceeding. Repeat the digest and isolated restore checks above. **Scores saved after this snapshot may be lost.** Confirm that loss with the owner before switching.

Preserve the old `ranked.sqlite`, `.lock`, `-wal`, `-shm` and `-journal` files that exist together in a new private quarantine directory. Keep the service home and Steam runtime in place. Confirm all five live paths are clear. Place only the verified standalone file at `/var/lib/precisionarena/ranked.sqlite` as `precisionarena`, mode `0600`, without overwriting anything. Recheck the digest, stats and replays at the fixed path before startup. Leave the server offline on any failure. For interrupted maintenance complete the [eligibility and cleanup checks](ranked-admin.md#protect-moderation-and-erasure-during-recovery) before any restart and [restore only the recorded state](#resume-after-moderation-or-erasure). Otherwise repeat the restricted operator checks, then resume boot startup and the timer. Keep quarantined copies subject to the same erasure rules.

### Rehearse backups locally

On Ubuntu after the [publish rehearsal](#match-the-windows-export-and-linux-publish), run the following with the same verified `build`. A missing test certificate stops startup before Steam. Private temporary directories simulate local and off-host storage. Fake service controls exercise the pause helper and simulate reboot while restores are suspended. Expect `BACKUP TEST PASS` without installing units, transferring data or changing any existing board.

~~~bash
(
  set -euo pipefail
  umask 077
  scratch=$(mktemp -d /tmp/pa-board.XXXXXXXX)
  trap 'rm -rf -- "$scratch"' EXIT
  cp -R -- "artifacts/ranked-server/$build/payload" "$scratch/server"
  server=$scratch/server/PrecisionArena.Server
  chmod 0700 "$server"
  fixture=$scratch/ranked.sqlite
  code=0
  (cd "$scratch/server" && env -i PATH=/usr/bin:/bin HOME="$scratch" \
    Ranked__ListenAddress=127.0.0.1 Ranked__CertificatePath="$scratch/missing.pfx" \
    Ranked__DatabasePath="$fixture" timeout -k 2 15 "$server") > "$scratch/log" 2>&1 || code=$?
  [[ $code == 1 && $(<"$scratch/log") == "Could not load the ranked certificate."* && -s "$fixture" ]]
  env -i PATH=/usr/bin:/bin HOME="$scratch" timeout -k 5 120 bash tools/ranked-host/test-backup.sh "$server" "$fixture"
)
~~~
