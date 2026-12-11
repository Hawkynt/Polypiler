#!/bin/bash
# Writes the source files of every pinned corpus repository (tooling/corpus/corpus.yaml) to <trees dir>/<checkout>/.
#   extract.sh <dir holding the clones> <trees dir>
# The clones are named as on the development host; each must contain its pin.
set -euo pipefail
src=$1; out=$2
while read -r dir pin; do
  mkdir -p "$out/$dir"
  git -C "$src/$dir" archive --format=tar "$pin" | tar -x -C "$out/$dir" --wildcards '*.cs' '*.bas' '*.BAS' '*.Bas' \
    '*.inc' '*.INC' '*.js' '*.mjs' '*.kt' '*.java' '*.c' '*.cpp' '*.cc' '*.h' '*.hpp' '*.py' 2>/dev/null || true
done <<'PINS'
PB-Compiler.Hawkynt 0d73acbea185a2597357d53f7ce9acb44758ba76
Hawkynt.github.io b3a8a8e92cbca83475986391c3cac56f0b185d29
MediaDroyd.Hawkynt 7f8b6b995cbe54a6afb290a900748393bf01e272
CompressionWorkbench.Hawkynt 21e609396e8fceb80e49185cc34cab7bce7f6483
PNGCrushCS.Hawkynt 9d8117695e12457bf0c1158d1fc6ebccc53acc45
PINS
