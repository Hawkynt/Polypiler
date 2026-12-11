#!/bin/sh
# Regenerates tests/fixtures/types/f80/x87/x87.tsv on an x86-64 host: x87.c compiled with gcc, run for every
# operator and rounding mode; the first 32 results are listed and all 10 000 hashed with SHA-256.
# Usage: regenerate-x87.sh <work directory>
set -eu
here=$(cd "$(dirname "$0")" && pwd)
work=$1
test "$(uname -m)" = x86_64
mkdir -p "$work"
gcc -O0 -frounding-math -o "$work/x87" "$here/x87.c" -lm
target="$here/../x87.tsv"
{
  echo "# x87 results of generate/x87.c (gcc long double, fesetround), 10 000 operations per operator and mode from SplitMix64 streams of the seed 206."
  echo "# Rows: operator, mode, index, result; 'digest' rows: the SHA-256 of all results, each in hex and a line feed."
  for op in add sub mul div sqrt rem to-f64 to-f32; do
    for mode in rne rtz rup rdn; do
      "$work/x87" "$op" "$mode" > "$work/out"
      head -n 32 "$work/out" | awk -v op="$op" -v mode="$mode" '{ printf "%s\t%s\t%d\t%s\n", op, mode, NR - 1, $0 }'
      printf '%s\t%s\tdigest\t%s\n' "$op" "$mode" "$(sha256sum "$work/out" | cut -d' ' -f1)"
    done
  done
} > "$target"
echo "gcc $(gcc -dumpfullversion)" > "$here/versions.txt"
