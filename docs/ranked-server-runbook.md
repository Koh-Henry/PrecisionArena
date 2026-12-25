# Ranked server runbook

This guide covers one privately shared Ranked Chaos build and one owner-operated Ubuntu host. Rental, installation, deployment and distribution each need separate owner approval. The local checks below require none of those actions. Never forward a home port, migrate a local board or upload a development certificate.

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

Both scripts use real local `linux-x64` self-contained publishes. The rehearsal changes copies in a disposable Git checkout and substitutes failing SSH and copy commands. Expect `DEPLOY TEST PASS` and `PUBLISH PASS`. The publish checks the preserved release report, zip SHA-256, full commit against clean HEAD, SDK and Valve natives. Its isolated restore leaves tracked lock files alone. A second publish must reproduce the same bytes. Preserve and investigate a conflict. Never replace a release under the same ID.

The release directory `artifacts/ranked-server/<buildId>/` contains only `release.json` and `payload/`. The JSON has `buildId`, full `commit` and `files`, an array of `{path, sha256}` pairs. Each path is one regular filename relative to `payload/`. Digests are lowercase SHA-256. Compare the manifest's own SHA-256 against the local value separately, then verify every entry and reject extra files or links. The payload includes `libsteam_api.so`, the .NET runtime, SQLite and the server. Keep `steam_api64.dll`, `steamclient.so`, operator configuration, credentials, databases and logs out of it.

On Ubuntu, set `build` to that ID in Bash, then run from the checkout. This takes the directory containing the manifest. It uses Python 3, coreutils and `systemd-analyze`, copies the binary to private temporary storage, verifies the staged unit and runs the host with a missing test certificate. Expect `SERVICE TEST PASS`. It never installs or starts a system service or signs in to Steam.

~~~bash
bash tools/ranked-host/test-service.sh "artifacts/ranked-server/$build"
~~~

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

Create `/etc/precisionarena/ranked.env` with just these network settings. The [unit](../tools/ranked-host/precisionarena.service) owns the stable paths, disk reserve, drain and existing-store requirement. [systemd](https://www.freedesktop.org/software/systemd/man/latest/systemd.exec.html#EnvironmentFile=) gives the file precedence over `Environment=`, so the unit checks for conflicting storage overrides before startup.

~~~text
Ranked__ListenAddress=0.0.0.0
Ranked__Port=7443
Ranked__ChannelPort=7443
Ranked__ChannelAdvertisedPort=7443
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

Install the checked `precisionarena.service` under `/etc/systemd/system/` as root, then run `systemctl daemon-reload`. Use the separate activation procedure to select the release. Once `current` is in place, require `systemd-analyze verify /etc/systemd/system/precisionarena.service` to pass. After successful operator checks, run `systemctl enable precisionarena.service` and confirm `systemctl is-enabled precisionarena.service`. Enable boot startup only for a verified working release.

Keep one writer. `systemctl stop precisionarena.service` allows 120 seconds for the 70-second drain plus 15 seconds of shutdown margin. Confirm a clean exit before switching binaries. Leave at least 1 GiB free for active rounds. Below that reserve, new starts are refused. Monitor `journalctl -u precisionarena.service` privately. The unit restarts on failure with a ten-second delay and at most three starts per five minutes. A missing, empty or unrecognized store must stay offline. Investigate paths, disk, permissions, schema and backups before resetting a failed service. Never disable `Ranked__RequireExistingDatabase=true` or generate another key to fix startup.
