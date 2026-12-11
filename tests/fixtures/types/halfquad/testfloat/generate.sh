#!/bin/sh
# Regenerates the Berkeley TestFloat vectors of binary16 and binary128 (#384):
#
#   generate.sh <directory of testfloat_gen>
#
# testfloat_gen of TestFloat 3e (ucb-bar/berkeley-testfloat-3 a9c849f1b0eb0264b626d9686ffae167d996e3be,
# built against SoftFloat 3e 7ba7965422693f5f45b41378481f25916673d3b1 for Linux-x86_64-GCC), level 1,
# seed 384, tininess detected after rounding, -exact for the conversions to integers. Every rounded
# function is generated in the five modes; of each run every n-th case is kept (n chosen so that a
# function keeps about 600 cases of binary128 and 1000 of binary16 per mode), always the same ones.
# One file per function, gzip -n: a line is "<mode> <operands> <result> <flags>" in TestFloat's hex.
set -eu
gen="$1/testfloat_gen"
out=$(dirname "$0")
modes="rnear_even rminMag rmin rmax rnear_maxMag"

run() { # <keep> <mode or -> <args...>
  keep=$1; mode=$2; shift 2
  if [ "$mode" = - ]; then opt=""; label=none; else opt="-$mode"; label=$mode; fi
  "$gen" -seed 384 -level 1 -tininessafter $opt "$@" | awk -v keep="$keep" -v label="$label" '{ lines[NR] = $0 } END { step = int(NR / keep); if (step < 1) step = 1; for (i = 1; i <= NR; i += step) print label, lines[i] }'
}

for f in f16 f128; do
  if [ $f = f16 ]; then keep=1000; else keep=600; fi
  for op in add sub mul div rem sqrt mulAdd; do
    for m in $modes; do run $keep $m ${f}_$op; done | gzip -n -9 > "$out/${f}_$op.tv.gz"
  done
  for op in eq le lt; do run $keep - ${f}_$op | gzip -n -9 > "$out/${f}_$op.tv.gz"; done
  for i in i32 i64 ui32 ui64; do
    for m in $modes; do run $keep $m ${i}_to_$f; done | gzip -n -9 > "$out/${i}_to_$f.tv.gz"
    for m in $modes; do run $keep $m -exact ${f}_to_$i; done | gzip -n -9 > "$out/${f}_to_$i.tv.gz"
  done
done
for pair in f16_to_f32 f16_to_f64 f16_to_f128 f32_to_f128 f64_to_f128; do
  run 1000 - $pair | gzip -n -9 > "$out/$pair.tv.gz"
done
for pair in f32_to_f16 f64_to_f16 f128_to_f16 f128_to_f32 f128_to_f64; do
  for m in $modes; do run 1000 $m $pair; done | gzip -n -9 > "$out/$pair.tv.gz"
done
