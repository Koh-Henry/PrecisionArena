#!/usr/bin/env bash
# The SSH uploader may stage bytes. Only the operator approves and switches releases.
set -euo pipefail
umask 077
export LC_ALL=C
root=/opt/precisionarena
releases=$root/releases
current=$root/current
unit=precisionarena.service
attempts=45
fail() { echo "Ranked release failed. $*" >&2; exit 1; }
valid() { [[ $1 =~ ^[0-9]{8}T[0-9]{6}Z-[0-9a-f]{7}$ ]]; }
[[ $# -ge 2 ]] && valid "$2" || fail 'Usage: release.sh verify|activate|rollback <buildId>'
action=$1
id=$2
exec 9<"$root"
flock -n 9 || fail 'Another release operation is running.'
[[ -d $releases && ! -L $releases ]] || fail 'Missing releases directory.'

# The trusted digest comes from the matched local publish, never from the upload.
inventory() {
    python3 -I - "$1" "$2" "$3" <<'PY'
import hashlib, json, pathlib, re, sys
path, build, digest = sys.argv[1:]
directory = pathlib.Path(path)
manifest = directory / "release.json"
payload = directory / "payload"

def require(test):
    if not test:
        sys.exit("Conflicting or invalid ranked release")

def regular(file):
    return not file.is_symlink() and file.is_file() and file.stat().st_nlink == 1

require(not directory.is_symlink() and set(directory.iterdir()) == {manifest, payload})
require(regular(manifest) and not payload.is_symlink() and payload.is_dir())
raw = manifest.read_bytes()
require(hashlib.sha256(raw).hexdigest() == digest)
data = json.loads(raw)
require(data["buildId"] == build and re.fullmatch(build[-7:] + "[0-9a-f]{33}", data["commit"]))
names = {"PrecisionArena.Server", "createdump", "appsettings.json", "PrecisionArena.Server.deps.json",
         "PrecisionArena.Server.runtimeconfig.json", "PrecisionArena.Server.staticwebassets.endpoints.json"}
files = {item["path"]: item["sha256"] for item in data["files"]}
require(len(files) == len(data["files"]) and set(files) == {file.name for file in payload.iterdir()})
require({"PrecisionArena.Server", "PrecisionArena.Server.dll", "Steamworks.NET.dll", "appsettings.json",
         "libcoreclr.so", "libe_sqlite3.so", "libsteam_api.so"} <= files.keys())
for name, expected in files.items():
    require(name.lower() not in {"steamclient.so", "steam_api64.dll"})
    require(name in names or re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_.-]*\.(dll|so)", name))
    file = payload / name
    require(regular(file) and hashlib.sha256(file.read_bytes()).hexdigest() == expected)
PY
}

if [[ $action == stage ]]; then
    [[ $# == 4 && $3 =~ ^[0-9a-f]{64}$ ]] || fail 'Expected the local SHA-256 and upload path.'
    upload=$4
    [[ $upload == "$releases/"* && ${upload##*/} =~ ^\.upload\.[a-zA-Z0-9]{8}$ &&
       ${upload%/*} == "$releases" && -O $upload && ! -L $upload && $(stat -c %a "$upload") == 700 ]] ||
        fail 'Expected a private upload under releases.'
    inventory "$upload" "$id" "$3"
    if [[ -e $releases/$id || -L $releases/$id ]]; then
        inventory "$releases/$id" "$id" "$3"
        rm -r -- "$upload"
    else
        # The parent directory limits traversal to the operator and service group.
        chmod 0644 "$upload/release.json" "$upload/payload/"*
        chmod 0755 "$upload/payload/PrecisionArena.Server" "$upload/payload" "$upload"
        mv -T -- "$upload" "$releases/$id"
    fi
    echo "STAGE PASS $id $3"
    exit 0
fi

verify() {
    local digest
    valid "$1" || return 1
    # This manual approval is independent of the upload and can be revoked.
    digest=$(awk -v id="$1" '$1 == id { if (NF != 4 || $3 != "steam-ok" || $4 != "schema-1") exit 1; print $2 }' \
        "$root/approved") || return 1
    [[ $digest =~ ^[0-9a-f]{64}$ && -x $releases/$1/payload/PrecisionArena.Server ]] || return 1
    inventory "$releases/$1" "$1" "$digest"
}
[[ $# == 2 ]] || fail 'Unexpected arguments.'
verify "$id" || fail 'Check the approved build, Steam policy, schema and digest.'
case $action in
    verify) echo "VERIFY PASS $id"; exit 0 ;;
    activate|rollback) ;;
    *) fail 'Use verify, activate or rollback.' ;;
esac

last=''
if [[ -f $root/last-good ]]; then
    last=$(<"$root/last-good")
    valid "$last" || fail 'Invalid last-good record.'
fi
if [[ $action == rollback && $id != "$last" ]]; then
    [[ -f $root/previous-good && $id == "$(<"$root/previous-good")" ]] ||
        fail 'Only a previously confirmed release can be restored.'
fi
echo 'Restrict TCP and UDP 7443 to the operator. Type restricted to continue.' >&2
read -r -t 120 reply && [[ $reply == restricted ]] || fail 'Access restriction unconfirmed.'

service() { sudo -n systemctl "$@" "$unit"; }
state() { sudo -n systemctl show "$unit" -p ActiveState -p MainPID -p Result -p InvocationID; }
stop() {
    local status prior_failure=''
    # A failed start may leave its result behind after stop. Never excuse a new drain failure.
    if [[ ${1:-} == recovery ]]; then
        status=$(state) || return 1
        if grep -Fxq MainPID=0 <<< "$status" && grep -Eq '^ActiveState=(inactive|activating|failed)$' <<< "$status"; then
            prior_failure=$(sed -En '/^Result=(exit-code|start-limit-hit)$/p' <<< "$status")
        fi
    fi
    service stop || return 1
    status=$(state) || return 1
    grep -Fxq MainPID=0 <<< "$status" || return 1
    if grep -Fxq ActiveState=inactive <<< "$status" && grep -Fxq Result=success <<< "$status"; then
        return 0
    fi
    [[ -n $prior_failure ]] && grep -Eq '^ActiveState=(failed|inactive)$' <<< "$status" &&
        grep -Fxq "$prior_failure" <<< "$status"
}
select_release() {
    ln -s -- "$releases/$1/payload" "$root/.next.$$" &&
        mv -Tf -- "$root/.next.$$" "$current"
}
stats() {
    sudo -n -u precisionarena env -i PATH=/usr/bin:/bin HOME=/var/lib/precisionarena \
        Ranked__DatabasePath=/var/lib/precisionarena/ranked.sqlite Ranked__RequireExistingDatabase=true \
        "$current/PrecisionArena.Server" admin stats
}
ready() {
    local status pid invocation listener transport latest
    # Retry warming listeners and Steam only while the same Type=exec process stays active.
    status=$(state) || return 2
    grep -Fxq ActiveState=active <<< "$status" && grep -Fxq Result=success <<< "$status" || return 2
    pid=$(sed -n 's/^MainPID=//p' <<< "$status")
    invocation=$(sed -n 's/^InvocationID=//p' <<< "$status")
    [[ $pid =~ ^[1-9][0-9]*$ && $invocation =~ ^[0-9a-f]{32}$ ]] || return 2
    [[ -z $started || $started == "$invocation" ]] || return 2
    started=$invocation
    for transport in tcp udp; do
        listener=$(sudo -n ss -H -4 -lnp "--$transport" 'sport = :7443') || return 1
        grep -Eq " 0\.0\.0\.0:7443 .*pid=$pid," <<< "$listener" || return 1
    done
    latest=$(sudo -n journalctl -q --no-pager -o cat "_SYSTEMD_INVOCATION_ID=$invocation" |
        grep -E 'Steam game server logged (on|off)$' | tail -1) || return 1
    [[ $latest == *'Steam game server logged on' ]] || return 1
}
start() {
    local attempt
    started=''
    service start || return 1
    for ((attempt = 0; attempt < attempts; attempt++)); do
        if ready; then
            stats || return 1
            return 0
        elif (( $? != 1 )); then
            return 1
        fi
        sleep 1
    done
    return 1
}

# The first board was initialized separately. Never run a backup with unverified binaries.
if [[ -L $current ]]; then
    prior=$(readlink "$current")
    prior=${prior%/payload}
    prior=${prior##*/}
    [[ $(readlink "$current") == "$releases/$prior/payload" ]] && verify "$prior" ||
        fail 'Investigate the current release before upgrading.'
    sudo -n systemctl start precisionarena-backup.service || fail 'Backup failed.'
elif [[ -e $current || -n $last ]]; then
    fail 'Investigate the missing or invalid current link before switching.'
fi
verify "$id" || fail 'Candidate approval or bytes changed.'
if [[ $action == rollback ]]; then
    stop recovery || fail 'Cannot confirm exit before rollback.'
else
    stop || fail 'Clean exit unconfirmed. No release switch attempted.'
fi
# A power loss must never start an unconfirmed candidate on boot.
service disable || fail 'Cannot suspend boot startup.'
boot=$(service is-enabled) || :
[[ $boot == disabled ]] || fail 'Could not confirm boot startup is disabled.'
select_release "$id"
if [[ $action == rollback ]]; then
    verify "$id" && service reset-failed || fail 'Could not prepare the confirmed rollback release.'
fi

recover() {
    trap - EXIT
    trap '' INT TERM HUP
    echo 'Activation incomplete. Keep ingress restricted.' >&2
    stop recovery || fail 'Cannot confirm exit. Inspect the service before switching.'
    if [[ -n $last ]] && verify "$last"; then
        [[ $last != "$id" ]] || fail 'Confirmed release offline. Investigate before retrying rollback.'
        select_release "$last" || fail 'Cannot restore the previous link.'
        # Manual starts share the candidate's limit. Reset only this stopped unit for the verified fallback.
        service reset-failed || fail 'Cannot clear the service start limit. Verified fallback remains offline.'
        if start; then
            echo "Restored $last. Repeat pinned sign-in before enabling boot or opening access." >&2
            exit 1
        fi
        stop recovery || fail 'Restored service did not stop cleanly.'
        fail 'Verified fallback remains selected and offline. Investigate before retrying rollback.'
    fi
    rm -- "$current"
    fail 'No healthy compatible fallback. Service offline.'
}
trap recover EXIT
trap 'exit 1' INT TERM HUP
start || fail 'Startup checks failed.'
echo "Sign in through the matching pinned Windows client. Type signed-in $id only after success." >&2
read -r -t 120 reply && [[ $reply == "signed-in $id" ]] || fail 'Pinned sign-in unconfirmed.'
[[ $(readlink "$current") == "$releases/$id/payload" ]] && verify "$id" || fail 'Release changed during sign-in.'
ready && stats || fail 'Service changed during sign-in.'
if [[ -n $last && $last != "$id" ]]; then
    echo "$last" > "$root/.previous-good.$$"
    mv -Tf -- "$root/.previous-good.$$" "$root/previous-good"
fi
echo "$id" > "$root/.last-good.$$"
mv -Tf -- "$root/.last-good.$$" "$root/last-good"
trap - EXIT INT TERM HUP
echo "ACTIVATION PASS $id. Keep ingress restricted until operator checks and boot enablement are complete."
