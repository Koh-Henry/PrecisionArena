#!/usr/bin/env bash
# Rehearse a local publish in isolation. Never invoke systemctl or load a real certificate or Steam account.
set -euo pipefail
umask 077
publish=$(realpath -e -- "${1:?usage: test-service.sh <publish-directory>}")
source_unit=$(dirname -- "$(realpath -e -- "$0")")/precisionarena.service
[[ -f "$source_unit" ]] || { echo 'Missing precisionarena.service' >&2; exit 1; }
scratch=$(mktemp -d /tmp/pa-service.XXXXXXXX)
trap 'rm -rf -- "$scratch"' EXIT
home=$scratch/var/lib/precisionarena
etc=$scratch/etc/precisionarena
current=$scratch/opt/precisionarena/current
server=$current/PrecisionArena.Server
db=$home/ranked.sqlite
unit=$scratch/precisionarena.service

# Check the exact inventory against the local, trusted publish before running the Linux apphost.
python3 - "$publish" <<'PY'
import hashlib, json, pathlib, sys
release = pathlib.Path(sys.argv[1])
manifest = json.loads((release / "release.json").read_text())
payload = release / "payload"
files = list(payload.iterdir())
if not files or any(p.is_symlink() or not p.is_file() for p in files):
    sys.exit("Expected a flat payload of regular files")
actual = {p.name: hashlib.sha256(p.read_bytes()).hexdigest() for p in files}
expected = {f["path"]: f["sha256"] for f in manifest["files"]}
if actual != expected or len(actual) != len(manifest["files"]) or manifest["buildId"] != release.name:
    sys.exit("Release inventory mismatch")
PY
mkdir -p "$home" "$etc" "$current"
cp -R -- "$publish/payload/." "$current/"
chmod 700 "$server"
printf 'Ranked__ListenAddress=127.0.0.1\n' > "$etc/ranked.env"
sed -e "s|/opt/precisionarena|$scratch/opt/precisionarena|g" \
    -e "s|/etc/precisionarena|$etc|g" \
    -e "s|/var/lib/precisionarena|$home|g" "$source_unit" > "$unit"
systemd-analyze verify "$unit"
for directive in 'User=precisionarena' 'UMask=0077' 'TimeoutStopSec=120s' 'Restart=on-failure' \
    'StartLimitIntervalSec=5min' 'StartLimitBurst=3' 'WantedBy=multi-user.target' \
    "ExecStart=$server" "EnvironmentFile=$etc/ranked.env" 'Environment=Ranked__MinFreeDiskMb=1024' \
    "ExecStartPre=/usr/bin/sha256sum --check --strict $etc/steamclient.sha256" 'Environment=Ranked__ShutdownDrainMs=70000' \
    "Environment=HOME=$home" "Environment=Ranked__DatabasePath=$db" "Environment=Ranked__CertificatePath=$etc/ranked.pfx" \
    'Environment=Ranked__RequireExistingDatabase=true'; do
    grep -Fxq "$directive" "$unit" || { echo "Missing $directive" >&2; exit 1; }
done

# Read the staged unit's literal assignments, with no inherited service or developer configuration.
mapfile -t settings < <(sed -n 's/^Environment=//p' "$unit")
run=(env -i PATH=/usr/bin:/bin "${settings[@]}" "$(<"$etc/ranked.env")" timeout -k 2 15)
# Check the real pre-start guard with exact overrides and aliases that .NET folds together.
guard=$(sed -z 's/\\\n[ \t]*/ /g' "$unit" | sed -n "s|^ExecStartPre=/usr/bin/awk '\(.*\)'$|\1|p")
[[ -n "$guard" ]]
"${run[@]}" awk "$guard"
for setting in "Ranked__DatabasePath=$scratch/other.sqlite" "Ranked__CertificatePath=$scratch/other.pfx" \
    Ranked__RequireExistingDatabase=false Ranked__ShutdownDrainMs=0 Ranked__MinFreeDiskMb=0 "HOME=$scratch"; do
    name=${setting%%=*}
    for alias in "${name^^}" "$name" "${name,,}" "${name/__/:}"; do
        status=0
        "${run[@]}" env "$alias=${setting#*=}" awk "$guard" || status=$?
        [[ $status == 1 ]] || { echo "Conflicting $alias accepted" >&2; exit 1; }
    done
done
echo 'SERVICE GUARD PASS (fixed settings and aliases checked)'

cd "$current"
expect_failure() {
    local reason=$1 status=0
    shift
    "${run[@]}" env "$@" "$server" > "$scratch/log" 2>&1 || status=$?
    if [[ $status != 1 || $(<"$scratch/log") != "$reason"* ]]; then
        echo "Expected exit 1 before Steam at '$reason', got $status" >&2
        exit 1
    fi
}

expect_failure 'Could not initialize ranked storage.'
[[ ! -e "$db" && -f "$db.lock" ]]
: > "$db"
expect_failure 'Could not initialize ranked storage.'
[[ -f "$db" && ! -s "$db" ]]

# Only explicit first setup may initialize. The missing PFX ends both positive controls before Steam.
expect_failure 'Could not load the ranked certificate.' Ranked__RequireExistingDatabase=false
[[ -s "$db" ]]
expect_failure 'Could not load the ranked certificate.'
"${run[@]}" "$server" admin stats | grep -Fx 'players=0 blocked=0 completed=0 aborted=0 invalidated=0 replays=0 eligible=0'
"${run[@]}" "$server" admin verify all | grep -Fx 'checked=0 failed=0'
echo 'SERVICE TEST PASS (unit verified, missing and empty stores refused, initialized store reopened)'
