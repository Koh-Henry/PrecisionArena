#!/usr/bin/env bash
# Runs the ranked network gate under netem inside WSL2. Usage: network_gate.sh <A|B|C|all> <binary dir> <reports dir>
# It never installs anything: run it as root with iproute2 (tc) already present.
set -euo pipefail

profiles_arg="${1:?usage: network_gate.sh <A|B|C|all> <binary dir> <reports dir>}"
bin_dir="${2:?usage: network_gate.sh <A|B|C|all> <binary dir> <reports dir>}"
reports="${3:?usage: network_gate.sh <A|B|C|all> <binary dir> <reports dir>}"

if [ "$(id -u)" -ne 0 ] || ! command -v tc >/dev/null 2>&1; then
    echo "iproute2 (tc) is needed; install it with the owner's go-ahead" >&2
    exit 1
fi

binary="$bin_dir/PrecisionArena.Ranked.NetworkGate"
if [ ! -f "$binary" ]; then
    echo "gate binary not found: $binary" >&2
    exit 1
fi

case "$profiles_arg" in
    all) profiles="A B C" ;;
    A|B|C) profiles="$profiles_arg" ;;
    *) echo "profile must be A, B, C or all" >&2; exit 2 ;;
esac

chmod +x "$binary"
mkdir -p "$reports"
trap 'tc qdisc del dev lo root 2>/dev/null || true' EXIT

failed=0
for profile in $profiles; do
    # shellcheck disable=SC2046
    tc qdisc replace dev lo root netem $("$binary" --netem "$profile")
    if "$binary" --profile "$profile" --rounds 20 --parallel 4 --out "$reports/$profile.json"; then
        echo "profile $profile: PASS"
    else
        echo "profile $profile: FAIL (see $reports/$profile.json)"
        failed=1
    fi
    tc qdisc del dev lo root 2>/dev/null || true
done

exit "$failed"
