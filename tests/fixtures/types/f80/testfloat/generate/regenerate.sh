#!/bin/sh
# Regenerates tests/fixtures/types/f80/testfloat/ with Berkeley TestFloat's testfloat_gen (level 1,
# tininess after rounding, the extF80 rounding precision 80) for every row of manifest.tsv:
# the cases of a two-operand function are kept one in 32, those of the others all.
# Usage: regenerate-testfloat.sh <testfloat_gen built from ucb-bar/berkeley-testfloat-3 at the commit generate/versions.txt records>
set -eu
here=$(cd "$(dirname "$0")" && pwd)
gen=$1
target="$here/.."
grep -v '^#' "$target/manifest.tsv" | while IFS="$(printf '\t')" read -r file function options step; do
  # shellcheck disable=SC2086
  "$gen" -level 1 -tininessafter $options "$function" | awk -v step="$step" '(NR - 1) % step == 0' > "$target/$file"
done
