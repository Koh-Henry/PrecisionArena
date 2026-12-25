#!/usr/bin/env bash
# admin backup owns SQLite verification and atomic publication. Only rotate after it succeeds.
set -euo pipefail
umask 077
export LC_ALL=C
fail() { echo "Ranked backup failed. $*" >&2; exit 1; }
[[ $# == 2 ]] || fail 'Usage: backup.sh <server-binary> <backup-directory>'
server=$(realpath -e -- "$1")
db=${Ranked__DatabasePath:?Set Ranked__DatabasePath to the hosted database}
[[ -x "$server" && -f "$server" ]] || fail 'Missing server binary.'
[[ "$db" == /* && -f "$db" && ! -L "$db" && -s "$db" ]] || fail 'Expected an existing absolute database path.'
[[ -d "$2" && ! -L "$2" && -O "$2" && $(stat -c %a -- "$2") == 700 ]] ||
    fail 'Use a private backup directory owned by the service user (0700).'
directory=$(realpath -e -- "$2")
[[ "$directory" != "$(dirname -- "$(realpath -e -- "$db")")" ]] || fail 'Use a separate backup directory.'
exec 9<"$directory"
flock -n 9 || fail 'Another backup is running.'

# Leave the host's 1 GiB reserve intact. A live WAL may add pages to the snapshot.
size=$(stat -c %s -- "$db")
if [[ -f "$db-wal" ]]; then
    wal=$(stat -c %s -- "$db-wal")
    size=$((size + wal))
fi
check_space() {
    local free
    free=$(df -B1 --output=avail -- "$1" | tail -n 1)
    (( free >= 1073741824 + $2 )) || fail "Low disk space on $1. Keep 1 GiB free after copying."
}
check_space "$db" 0
check_space "$directory" "$size"

# Reserve this exact UTC format for the helper. Bash expands the glob in C sort order.
completed=()
for file in "$directory"/ranked-*.sqlite; do
    [[ ${file##*/} =~ ^ranked-[0-9]{8}T[0-9]{6}\.[0-9]{9}Z\.sqlite$ ]] || continue
    [[ -f "$file" && -s "$file" && -O "$file" && ! -L "$file" ]] || continue
    [[ $(stat -c '%a:%h' -- "$file") == 600:1 ]] || continue
    completed+=("$file")
done
stamp=$(date -u +%Y%m%dT%H%M%S.%NZ)
snapshot=$directory/ranked-$stamp.sqlite
if (( ${#completed[@]} )) && [[ "$snapshot" < "${completed[-1]}" ]]; then
    fail 'Check the host clock before retrying.'
fi
# .NET treats configuration keys case-insensitively. Pass only the checked database path.
result=$(env -i PATH=/usr/bin:/bin HOME="${HOME:-/}" Ranked__DatabasePath="$db" \
    Ranked__RequireExistingDatabase=true "$server" admin backup "$snapshot") || fail 'admin backup did not complete.'
[[ "$result" == 'Backup verified.' && -f "$snapshot" && -s "$snapshot" && ! -L "$snapshot" ]] ||
    fail 'No verified snapshot was published.'

# Keep the new snapshot and the 13 most recent older copies.
for ((i = 0; i < ${#completed[@]} - 13; i++)); do
    rm -- "${completed[i]}"
done
printf '%s\n' "$snapshot"
