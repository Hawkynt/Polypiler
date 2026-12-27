#!/usr/bin/env python3
"""
Writes vectors.tsv: bf16 FAdd, FSub, FMul and FDiv results from ml_dtypes (the JAX/TensorFlow
bfloat16), 10 000 operand pairs per operation. The operands are bf16 bit patterns drawn with SplitMix64
from the seed 215, one 64-bit draw per pair: a = bits 0..15, b = bits 16..31; the operations draw in
the order FAdd, FSub, FMul, FDiv from one stream. Each data line is "<op>\t<first index>\t<results>",
the results the 4-digit hexadecimal bf16 patterns of 100 consecutive pairs.

    python3 generate.py <output file>
"""

import sys

import ml_dtypes
import numpy as np

SEED = 215
COUNT = 10_000
PER_LINE = 100
MASK = (1 << 64) - 1
OPS = [("FAdd", np.add), ("FSub", np.subtract), ("FMul", np.multiply), ("FDiv", np.divide)]


def splitmix64(state):
    while True:
        state = (state + 0x9E3779B97F4A7C15) & MASK
        z = state
        z = ((z ^ (z >> 30)) * 0xBF58476D1CE4E5B9) & MASK
        z = ((z ^ (z >> 27)) * 0x94D049BB133111EB) & MASK
        yield z ^ (z >> 31)


def main():
    draws = splitmix64(SEED)
    lines = [
        "# bf16 arithmetic: <op>\\t<first index>\\t<results>, each result 4 hex digits, "
        f"{PER_LINE} per line. Source: ml_dtypes {ml_dtypes.__version__} bfloat16, numpy {np.__version__}, "
        f"SplitMix64 seed {SEED}, {COUNT} pairs per op (a = draw bits 0..15, b = bits 16..31)."
    ]
    with np.errstate(all="ignore"):
        for name, op in OPS:
            raw = [next(draws) for _ in range(COUNT)]
            a = np.array([r & 0xFFFF for r in raw], dtype=np.uint16).view(ml_dtypes.bfloat16)
            b = np.array([(r >> 16) & 0xFFFF for r in raw], dtype=np.uint16).view(ml_dtypes.bfloat16)
            results = op(a, b).astype(ml_dtypes.bfloat16).view(np.uint16)
            for first in range(0, COUNT, PER_LINE):
                chunk = "".join(f"{int(v):04x}" for v in results[first:first + PER_LINE])
                lines.append(f"{name}\t{first}\t{chunk}")
    with open(sys.argv[1], "w", newline="\n") as out:
        out.write("\n".join(lines) + "\n")


if __name__ == "__main__":
    main()
