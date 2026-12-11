#!/bin/sh
# Checks the remote action invocation (ADR-035) against the shells installed here: for each login shell, the exec
# command `sh -c '<script>'` is run the way sshd runs it (`<login shell> -c '<command>'`), with only the payload on
# standard input. The script's `cat` must receive the payload byte for byte, for 0 B, 1 B, 1,000 B and 4 MiB.
#
# Usage: tests/shell/remote-action-payload.sh [shell...]
# Without arguments it tries dash, bash, busybox ash, zsh, ksh, mksh, posh, yash, fish, tcsh and csh, skipping the
# ones not installed.
# Exits 1 when any installed shell loses or changes a byte.
set -eu

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT INT TERM

# The same shape as a registered action: one line, no single quote, no backslash, no "!".
script='d="$TARGET_DIR"; mkdir -p "$d" && cat > "$d/payload.new" && mv "$d/payload.new" "$d/payload" && echo ok'
command="sh -c '$script'"

hash_of() {
  if command -v sha256sum >/dev/null 2>&1; then sha256sum "$1" | cut -d ' ' -f 1; else shasum -a 256 "$1" | cut -d ' ' -f 1; fi
}

for size in 0 1 1000 4194304; do
  head -c "$size" /dev/urandom > "$work/in.$size"
done

if [ "$#" -eq 0 ]; then
  set -- dash bash "busybox ash" zsh ksh mksh posh yash fish tcsh csh
fi

failed=0
for shell in "$@"; do
  first=${shell%% *}
  if ! command -v "$first" >/dev/null 2>&1; then
    echo "skip  $shell (not installed)"
    continue
  fi

  for size in 0 1 1000 4194304; do
    out="$work/out"
    rm -rf "$out"
    # shellcheck disable=SC2086 # "busybox ash" is two words on purpose.
    result=$(TARGET_DIR="$out" $shell -c "$command" < "$work/in.$size") || result="exit $?"
    if [ "$result" = ok ] && [ -f "$out/payload" ] && [ "$(hash_of "$out/payload")" = "$(hash_of "$work/in.$size")" ]; then
      echo "ok    $shell $size B"
    else
      echo "FAIL  $shell $size B ($result)"
      failed=1
    fi
  done
done

exit "$failed"
