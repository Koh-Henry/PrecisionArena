#!/usr/bin/env bash
# Use only a disposable initialized board. All changes go to a private copy.
set -euo pipefail
umask 077
server=$(realpath -e -- "${1:?usage: test-backup.sh <server-binary> <disposable-database>}")
fixture=$(realpath -e -- "${2:?expected a disposable initialized database}")
tools=$(dirname -- "$(realpath -e -- "$0")")
helper=$tools/backup.sh
[[ -f "$helper" ]] || { echo 'Missing backup.sh' >&2; exit 1; }
root=$(mktemp -d /tmp/pa-backup.XXXXXXXX)
trap 'rm -rf -- "$root"' EXIT
backups=$root/backups
db=$root/ranked.sqlite
mkdir "$backups"
# Verify temporary copies of both units without installing or starting them.
unit=$root/precisionarena-backup
install -m 0700 "$helper" "$root/backup.sh"
sed -e "s|/opt/precisionarena/current|$(dirname -- "$server")|g" \
    -e "s|/opt/precisionarena/backup.sh|$root/backup.sh|g" \
    -e "s|/var/lib/precisionarena|$root|g" \
    -e "s|/var/backups/precisionarena|$backups|g" \
    "$tools/precisionarena-backup.service" > "$unit.service"
install -m 0600 "$tools/precisionarena-backup.timer" "$unit.timer"
systemd-analyze verify "$unit.service" "$unit.timer"
for setting in 'User=precisionarena' 'UMask=0077' 'Environment=Ranked__RequireExistingDatabase=true' \
    "Environment=Ranked__DatabasePath=$db" "ExecStart=$root/backup.sh $server $backups"; do
    grep -Fxq "$setting" "$unit.service"
done
grep -Fxq 'OnCalendar=*-*-* 03:00:00 UTC' "$unit.timer"
grep -Fxq 'Persistent=true' "$unit.timer"
echo 'BACKUP UNITS PASS (daily timer and service verified)'

cd "$(dirname -- "$server")"
# Isolate all commands from developer settings, including mixed-case database overrides.
admin() {
    local source=$1
    shift
    env -i PATH=/usr/bin:/bin HOME="$root" Ranked__RequireExistingDatabase=true \
        Ranked__DatabasePath="$source" "$server" admin "$@"
}
admin "$fixture" backup "$db" > /dev/null
export RANKED__DATABASEPATH=$root/missing-alias.sqlite
export Ranked__DatabasePath=$db
save() { bash "$helper" "$server" "$backups"; }
inventory() { find "$backups" -mindepth 1 -printf '%f\n' | LC_ALL=C sort; }

# Rotation must only touch the helper's own completed copies.
unrelated=$backups/unrelated.sqlite
partial=$backups/ranked-19990101T010203.000000000Z.sqlite.partial
printf 'keep\n' > "$unrelated"
printf 'interrupted\n' > "$partial"
earlier=("$partial")
for ((i = 1; i <= 15; i++)); do
    path=$(save)
    earlier+=("$path")
    [[ "$path" == "$backups/"* && -f "$path" && -s "$path" && ! -L "$path" ]]
    [[ $(stat -c %a -- "$path") == 600 ]]
    if (( i == 1 )); then first=$path; fi
    if (( i == 2 )); then second=$path; fi
done
[[ ! -e "$first" && -s "$second" ]]
[[ $(inventory | grep -c '^ranked-.*\.sqlite$') == 14 ]]
[[ $(<"$unrelated") == keep && $(<"$partial") == interrupted ]]

# A real failed sixteenth copy must leave the complete inventory unchanged.
printf 'invalid database\n' > "$root/bad.sqlite"
expect_failure() {
    local before
    before=$(inventory)
    if "$@" > "$root/out" 2> "$root/error"; then
        echo 'Expected backup failure' >&2
        exit 1
    fi
    [[ ! -s "$root/out" && -s "$root/error" && $(inventory) == "$before" ]]
}
Ranked__DatabasePath=$root/bad.sqlite expect_failure save
exec 8<"$backups"
flock -n 8
expect_failure save
exec 8<&-
# A success message alone cannot substitute for a published snapshot.
printf '%s\n' '#!/bin/bash' 'echo "Backup verified."' > "$root/no-copy"
chmod 0700 "$root/no-copy"
expect_failure bash "$helper" "$root/no-copy" "$backups"
printf '%s\n' '#!/bin/bash' 'echo 1024' > "$root/df"
chmod 0700 "$root/df"
PATH="$root:$PATH" expect_failure save
grep -Fq 'Low disk space' "$root/error"
echo 'BACKUP ROTATION PASS (15 copies, 14 retained, failed copy preserved the directory)'

# The operator owns this off-host list. Re-read it from disk between steps.
vault=$root/off-host
mkdir "$vault"
list=$vault/restore-status
status() {
    printf '%s\n' "$@" > "$list.new"
    mv -T -- "$list.new" "$list"
}
eligible_count() { awk '$2 == "eligible" { n++ } END { print n+0 }' "$list"; }
copy_and_check() {
    local snapshot=$1 offsite=$vault/${1##*/} isolated expected actual
    [[ ! -e "$offsite" ]]
    cp -- "$snapshot" "$offsite"
    isolated=$(mktemp -d "$root/restore.XXXXXXXX")
    cp -- "$offsite" "$isolated/ranked.sqlite"
    (cd "$backups" && sha256sum -- "${snapshot##*/}") > "$root/check"
    (cd "$vault" && sha256sum --check --strict --status "$root/check")
    cmp -- "$offsite" "$isolated/ranked.sqlite"
    expected=$(admin "$snapshot" stats)
    actual=$(admin "$isolated/ranked.sqlite" stats)
    [[ "$actual" == "$expected" && "$actual" == "$(admin "$db" stats)" ]]
    admin "$isolated/ranked.sqlite" verify all | grep -Ex 'checked=[0-9]+ failed=0'
    rm -rf -- "$isolated"
}

# A fresh off-host copy is required after each decision, even before first sign-in.
old=${path##*/}
copy_and_check "$path"
status "$old eligible"
status "$old suspended"
[[ $(eligible_count) == 0 ]]
admin "$db" block 7 | grep -Fx 'Decision saved.'
path=$(save)
earlier+=("$path")
blocked=${path##*/}
copy_and_check "$path"
status "$old retired" "$blocked eligible"

# The disposable server is already stopped and drained. Repeat the preview before confirming.
preview=$(admin "$db" forget 7)
[[ "$preview" == 'preview players=1 '* && "$(admin "$db" forget 7)" == "$preview" ]]
status "$old retired" "$blocked suspended"
[[ $(eligible_count) == 0 ]]
admin "$db" forget 7 --confirm | grep -Fx "erased ${preview#preview }"
Ranked__DatabasePath=$root/bad.sqlite expect_failure save
[[ $(eligible_count) == 0 ]]

# Interrupt transfer after local verification. Resuming from the list must still allow no restore.
(
    path=$(save)
    head -c 10 "$path" > "$vault/${path##*/}.partial"
    if cmp -s -- "$path" "$vault/${path##*/}.partial"; then exit 1; fi
)
[[ $(eligible_count) == 0 && -f "$vault/$blocked" ]]
path=$(save)
copy_and_check "$path"
[[ $(eligible_count) == 0 ]]
rm -f -- "${earlier[@]}" "$vault/$old" "$vault/$blocked"
for file in "${earlier[@]}" "$vault/$old" "$vault/$blocked"; do [[ ! -e "$file" ]]; done
status "$old retired" "$blocked retired" "${path##*/} eligible"
[[ $(eligible_count) == 1 && $(<"$unrelated") == keep ]]
if admin "$vault/${path##*/}" forget 7 2> "$root/error"; then
    echo 'Restored an erased player' >&2
    exit 1
fi
grep -Fxq 'Ranked command target not found.' "$root/error"
echo 'BACKUP TEST PASS (isolated restore, interrupted erasure recovery, no earlier eligible snapshot)'
