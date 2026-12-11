#!/usr/bin/env bash
# Runs every generated script of the spike #2232 in DOSBox-X (headless, cycles=max) three times and
# writes the wall-clock seconds and whether the output equals the expected results. A script runs as
# K.BAT, so that names longer than 8.3 work; EMPTY.BAT measures the start-up of DOSBox-X alone.
set -euo pipefail
dir=$1
cd "$dir"
printf '@ECHO OFF\r\n' > EMPTY.BAT
expected_of() {
  case $1 in
    BASE) echo baseline.expected.txt ;;
    OPT1) echo option1-nibble.expected.txt ;;
    OPT2) echo option2-byte.expected.txt ;;
    EMPTY) echo ;;
    *) echo "${1%%.*}.expected.txt" ;;
  esac
}
echo "| Script | Run | Seconds | Output equals expected |" > dosbox.md
echo "| --- | ---: | ---: | --- |" >> dosbox.md
for file in EMPTY.BAT $(ls *.BASE.BAT *.OPT1.BAT *.OPT2.BAT 2>/dev/null | sort) BASE.BAT OPT1.BAT OPT2.BAT; do
  [ -f "$file" ] || continue
  script=${file%.BAT}
  exp=$(expected_of "$script")
  runs="1 2 3"; case $script in BASE|OPT1|OPT2) runs=1 ;; esac
  for run in $runs; do
    work=$(mktemp -d -p "$PWD")
    cp "$file" "$work/K.BAT"
    printf '[sdl]\r\nautolock=false\r\n[dosbox]\r\nquit warning=false\r\nfastbioslogo=true\r\nstartbanner=false\r\n[cpu]\r\ncycles=max\r\n[autoexec]\r\nmount c .\r\nc:\r\nCOMMAND /E:32768 /C K.BAT > OUT.TXT\r\nexit\r\n' > "$work/dosbox.conf"
    start=$(date +%s.%N)
    (cd "$work" && SDL_VIDEODRIVER=dummy SDL_AUDIODRIVER=dummy timeout 900 dosbox-x -fastlaunch -nomenu -conf dosbox.conf > dosbox.log 2>&1) || true
    end=$(date +%s.%N)
    ok=n/a
    if [ -n "$exp" ]; then
      if [ -f "$work/OUT.TXT" ] && diff <(tr -d '\r' < "$work/OUT.TXT" | sed '/^$/d') <(tr -d '\r' < "$exp" | sed '/^$/d') > /dev/null; then ok=yes; else ok=no; fi
      [ "$run" = 1 ] && cp "$work/OUT.TXT" "$script.dosbox.out" 2>/dev/null || true
    fi
    echo "| $script | $run | $(echo "$end - $start" | bc) | $ok |" >> dosbox.md
  done
done
cat dosbox.md
