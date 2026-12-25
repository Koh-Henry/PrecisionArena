#!/usr/bin/env bash
# Exercise the real switch in a private tree with fake service and operator checks.
set -euo pipefail
umask 077
source=$(dirname -- "$(realpath -e -- "$0")")/release.sh
[[ -f "$source" ]] || { echo 'Missing release.sh' >&2; exit 1; }
export fixture
fixture=$(mktemp -d /tmp/pa-switch.XXXXXXXX)
trap 'rm -rf -- "$fixture"' EXIT
root=$fixture/opt/precisionarena
switch=$root/release.sh
mkdir -p "$root/releases" "$fixture/var/lib/precisionarena" "$fixture/etc/precisionarena" "$fixture/bin"
printf 'board\n' > "$fixture/var/lib/precisionarena/ranked.sqlite"
printf 'key\n' > "$fixture/etc/precisionarena/ranked.pfx"
sed -e "s|/opt/precisionarena|$root|g" -e "s|/var/lib/precisionarena|$fixture/var/lib/precisionarena|g" \
    -e "s|/etc/precisionarena|$fixture/etc/precisionarena|g" -e 's/^attempts=.*/attempts=3/' "$source" > "$switch"
export PATH="$fixture/bin:/usr/bin:/bin"
cat > "$fixture/bin/sudo" <<'FAKE'
#!/usr/bin/env bash
set -euo pipefail
cd "$fixture"
[[ $1 == -n ]]
shift
printf '%s\n' "$*" >> events
current=$(readlink opt/precisionarena/current || :)
build=$(basename "$(dirname "$current")")
case "$1" in
    systemctl)
        case "$2 $3" in
            'start precisionarena-backup.service') [[ ! -f fail-backup ]] ;;
            'stop precisionarena.service')
                [[ ! -f fail-stop ]]
                if [[ -f fail-drain-$build ]]; then touch timed-out; fi
                if [[ -f running && -f crash-$build ]]; then touch crashed; fi
                rm -f running ;;
            'disable precisionarena.service') if [[ ! -f fail-disable ]]; then rm -f enabled; fi ;;
            'is-enabled precisionarena.service')
                if [[ -f enabled ]]; then echo enabled; else echo disabled; exit 1; fi ;;
            'reset-failed precisionarena.service')
                [[ ! -f running && ! -f enabled ]]
                [[ $build == "$(<opt/precisionarena/last-good)" || $build == "$(<opt/precisionarena/previous-good)" ]]
                rm -f limited crashed
                if [[ -f budget ]]; then echo 0 > budget; fi ;;
            'start precisionarena.service')
                [[ ! -f running && -x $current/PrecisionArena.Server ]]
                if [[ -f budget ]]; then
                    if (( $(<budget) >= 3 )); then touch limited; exit 1; fi
                    echo $(( $(<budget) + 1 )) > budget
                fi
                printf '%s\n' "$build" >> starts
                touch running
                if [[ -f revoke ]]; then sed -i "/^$(<revoke) /s/schema-1/schema-2/" opt/precisionarena/approved; fi
                [[ ! -f fail-start-$build ]] ;;
            'show precisionarena.service')
                if [[ -f limited ]]; then
                    printf '%s\n' ActiveState=failed MainPID=0 Result=start-limit-hit
                    exit 0
                elif [[ -f crashed ]]; then
                    printf '%s\n' ActiveState=failed MainPID=0 Result=exit-code
                    exit 0
                elif [[ -f running && -f crash-$build ]]; then
                    printf '%s\n' ActiveState=activating MainPID=0 Result=exit-code
                    exit 0
                elif [[ -f running ]]; then
                    echo 'ActiveState=active'
                    echo 'MainPID=123'
                    if [[ -f restarted ]]; then echo 'InvocationID=12341234123412341234123412341234'
                    else echo 'InvocationID=abcdabcdabcdabcdabcdabcdabcdabcd'; fi
                else
                    echo 'ActiveState=inactive'
                    echo 'MainPID=0'
                fi
                if [[ -f timed-out ]]; then echo 'Result=timeout'; else echo 'Result=success'; fi ;;
            *) exit 5 ;;
        esac ;;
    ss)
        [[ $* == *7443* ]]
        [[ $* != *udp* || ! -f fail-udp-$build ]] || exit 0
        [[ $* != *tcp* || ! -f fail-tcp-$build ]] || exit 0
        echo 'LISTEN 0 512 0.0.0.0:7443 0.0.0.0:* users:(("PrecisionArena",pid=123,fd=92))' ;;
    journalctl)
        [[ $* == *'_SYSTEMD_INVOCATION_ID=abcdabcdabcdabcdabcdabcdabcdabcd'* ||
           $* == *'_SYSTEMD_INVOCATION_ID=12341234123412341234123412341234'* ]]
        echo 'Steam game server logged on'
        if [[ -f fail-steam-$build ]]; then echo 'Steam game server logged off'; fi ;;
    -u)
        [[ $2 == precisionarena && $* == *"Ranked__DatabasePath=$fixture/var/lib/precisionarena/ranked.sqlite"* ]]
        [[ $* == *'/PrecisionArena.Server admin stats' && ! -f fail-stats-$build ]]
        if [[ -f restart-$build ]]; then touch restarted; fi
        if [[ -f interrupt-$build ]]; then kill -TERM "$PPID"; fi
        echo 'players=0 blocked=0 completed=0 aborted=0 invalidated=0 replays=0 eligible=0' ;;
    *) exit 5 ;;
esac
FAKE
chmod +x "$fixture/bin/sudo"
# Even a future accidental direct invocation must never reach the local services.
printf '#!/usr/bin/env bash\necho wait >> "$fixture/events"\n' > "$fixture/bin/sleep"
chmod +x "$fixture/bin/sleep"
for tool in systemctl journalctl ss; do ln -s /bin/false "$fixture/bin/$tool"; done
cd "$fixture"
touch starts events
a=20261225T010000Z-a111111
b=20261225T020000Z-b222222
old=20261224T000000Z-e62f70e
upload() {
    incoming=$(mktemp -d "$root/releases/.upload.XXXXXXXX")
    mkdir "$incoming/payload"
    python3 - "$incoming" "$1" <<'PY'
import hashlib, json, pathlib, sys
folder, build = pathlib.Path(sys.argv[1]), sys.argv[2]
files = []
for name in ("PrecisionArena.Server", "PrecisionArena.Server.dll", "Steamworks.NET.dll", "appsettings.json",
             "liblinux.so", "libsteam_api.so", "libe_sqlite3.so", "libcoreclr.so"):
    data = (build + name).encode()
    (folder / "payload" / name).write_bytes(data)
    files.append(dict(path=name, sha256=hashlib.sha256(data).hexdigest()))
(folder / "release.json").write_text(json.dumps(dict(buildId=build, commit=build[-7:] + "0"*33, files=files)))
PY
    digest=$(sha256sum "$incoming/release.json" | cut -d' ' -f1)
}
run() { bash "$switch" "$@"; }
reject() {
    if run "$@" > refused 2>&1; then echo "Unexpected success: $*" >&2; exit 1; fi
}
approve() { echo "$1 $digest steam-ok schema-1" >> "$root/approved"; }
active() { [[ -f running && $(readlink "$root/current") == "$root/releases/$1/payload" ]]; }
offline() { [[ ! -f running && ! -L $root/current && ! -f enabled ]]; }
signed() { printf 'restricted\nsigned-in %s\n' "$1"; }

upload "$a"
echo damaged >> "$incoming/payload/PrecisionArena.Server"
reject stage "$a" "$digest" "$incoming"
[[ ! -e $root/releases/$a ]]
upload "$a"
ln -s "$fixture/etc/precisionarena/ranked.pfx" "$incoming/payload/secret"
reject stage "$a" "$digest" "$incoming"
upload "$a"
reject stage "$a" "$digest" "$root/releases"
reject stage "$a" "$digest"0 "$incoming"
run stage "$a" "$digest" "$incoming"
reject verify "$a"
approve "$a"
run verify "$a"
inode=$(stat -c %i "$root/releases/$a")
upload "$a"
run stage "$a" "$digest" "$incoming"
[[ $(stat -c %i "$root/releases/$a") == "$inode" && -x $root/releases/$a/payload/PrecisionArena.Server ]]
upload "$a"
echo >> "$incoming/release.json"
digest=$(sha256sum "$incoming/release.json" | cut -d' ' -f1)
reject stage "$a" "$digest" "$incoming"
run verify "$a"
upload "$old"
run stage "$old" "$digest" "$incoming"
echo "$old $digest legacy schema-1" >> "$root/approved"
reject activate "$old" < <(signed "$old")
reject rollback "$old" < <(signed "$old")
reject activate "$a" < /dev/null
(
    exec 8<"$root"
    flock -n 8
    reject activate "$a" < <(signed "$a")
)
[[ ! -s events && ! -s starts && ! -L $root/current ]]

touch fail-disable enabled
reject activate "$a" < <(signed "$a")
[[ ! -s starts && ! -L $root/current ]]
rm fail-disable
touch "fail-start-$a" enabled
reject activate "$a" < <(signed "$a")
offline
[[ ! -e $root/last-good ]]
rm "fail-start-$a"
reject activate "$a" <<< restricted
offline
[[ ! -e $root/last-good ]]
run activate "$a" < <(signed "$a")
active "$a"
[[ $(<"$root/last-good") == "$a" ]]
prior=$(readlink "$root/current")
upload "$b"
echo changed >> "$incoming/release.json"
reject stage "$b" "$digest" "$incoming"
[[ $(readlink "$root/current") == "$prior" ]]
upload "$b"
run stage "$b" "$digest" "$incoming"
approve "$b"
run verify "$b"
active "$a"
for failure in fail-backup fail-stop timed-out; do
    : > starts
    : > events
    touch "$failure"
    reject activate "$b" < <(signed "$b")
    [[ ! -s starts && $(readlink "$root/current") == "$prior" ]]
    if [[ $failure == fail-backup ]]; then ! grep -q 'systemctl stop' events || exit 1; fi
    rm "$failure"
    touch running
done

for check in start tcp udp steam stats; do
    : > starts
    touch "fail-$check-$b"
    reject activate "$b" < <(signed "$b")
    active "$a"
    [[ $(<starts) == "$b"$'\n'"$a" && $(<"$root/last-good") == "$a" ]]
    rm "fail-$check-$b"
done
for signal in interrupt restart; do
    touch "$signal-$b"
    reject activate "$b" < <(signed "$b")
    active "$a"
    [[ $(<"$root/last-good") == "$a" ]]
    rm -f "$signal-$b" restarted
done
reject activate "$b" <<< restricted
active "$a"
[[ $(<"$root/last-good") == "$a" ]]
reject rollback "$b" < <(signed "$b")
active "$a"
run activate "$b" < <(signed "$b")
active "$b"
[[ $(<"$root/last-good") == "$b" ]]
run rollback "$a" < <(signed "$a")
active "$a"
[[ $(<"$root/last-good") == "$a" ]]

# A new drain timeout still blocks recovery, even if no process remains.
: > events
touch "fail-start-$b" "fail-drain-$b"
reject activate "$b" < <(signed "$b")
reject rollback "$a" < <(signed "$a")
[[ ! -f running && $(readlink "$root/current") == "$root/releases/$b/payload" ]]
if grep -q reset-failed events; then echo 'Start limit reset after drain failure' >&2; exit 1; fi
rm "fail-start-$b" "fail-drain-$b" timed-out
run rollback "$a" < <(signed "$a")
active "$a"

# Two starts are already in the five-minute window. A crash consumes the last one.
: > events
echo 2 > budget
touch "crash-$b"
reject activate "$b" < <(signed "$b")
active "$a" || { echo 'No fallback after exhausted start budget' >&2; exit 1; }
[[ $(<budget) == 1 && $(grep -c 'systemctl reset-failed precisionarena.service' events) == 1 ]]
if grep -Fxq wait events; then echo 'Continued polling a crashing candidate' >&2; exit 1; fi
rm "crash-$b"

# A candidate rejected immediately by systemd must not strand the approved fallback.
echo 3 > budget
reject activate "$b" < <(signed "$b")
active "$a"
[[ $(<budget) == 1 && ! -f limited ]]
rm budget

# If the fallback cannot start, leave it selected and offline for a guarded manual retry.
touch "fail-start-$a" "fail-start-$b"
reject activate "$b" < <(signed "$b")
[[ ! -f running && ! -f enabled && $(<"$root/last-good") == "$a" ]]
[[ $(readlink "$root/current") == "$prior" ]] || { echo 'Failed fallback lost the verified link' >&2; exit 1; }
rm "fail-start-$a" "fail-start-$b"
run rollback "$a" < <(signed "$a")
active "$a"

# Never run backup with a revoked current release. Revoke during startup to exercise fallback.
sed -i "/^$a /s/schema-1/schema-2/" "$root/approved"
: > events
reject activate "$b" < <(signed "$b")
active "$a"
[[ ! -s events ]]
sed -i "/^$a /s/schema-2/schema-1/" "$root/approved"
echo "$a" > revoke
touch "fail-start-$b"
reject activate "$b" < <(signed "$b")
offline
reject rollback "$a" < <(signed "$a")
if grep -q reset-failed events; then echo 'Start limit reset for revoked fallback' >&2; exit 1; fi
[[ $(<var/lib/precisionarena/ranked.sqlite) == board && $(<etc/precisionarena/ranked.pfx) == key ]]
echo 'RELEASE TEST PASS (private staging, approvals, clean stop, health, sign-in, rollback, start limit, offline retry)'
