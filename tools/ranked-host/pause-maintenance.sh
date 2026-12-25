#!/usr/bin/env bash
# Record prior state off-host before calling. A live game may continue during moderation.
set -euo pipefail
game=precisionarena.service
timer=precisionarena-backup.timer
backup=precisionarena-backup.service

require_state() {
    local actual
    actual=$(systemctl show "$1" -p "$2" --value)
    [[ $actual == "$3" ]] || { echo "Expected $1 $2=$3, found $actual" >&2; exit 1; }
}

sudo -n systemctl disable "$game"
sudo -n systemctl disable --now "$timer"
require_state "$game" UnitFileState disabled
require_state "$timer" UnitFileState disabled
require_state "$timer" ActiveState inactive

# The oneshot backup can remain activating for the entire copy. Let it finish.
while true; do
    state=$(systemctl show "$backup" -p ActiveState --value)
    case "$state" in
        inactive) break ;;
        activating|active|deactivating) sleep 1 ;;
        *) echo "Unexpected backup state $state" >&2; exit 1 ;;
    esac
done
require_state "$backup" MainPID 0
require_state "$backup" Result success
echo 'MAINTENANCE PAUSE PASS (boot disabled, timer stopped, backup idle)'
