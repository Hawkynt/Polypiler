#!/usr/bin/env python3
"""
Writes arith.tsv.gz: SoftPosit's results for posit8 (es 0), posit16 (es 1) and posit32 (es 2) on
10 000 operand pairs per operation and width, drawn by Python's random.Random(214) as uniform bit
patterns (NaR and zero included), and on 10 000 f64 values per width converted with SoftPosit's
conversion from double. Extends FrameworkExtensions' generate_golden.py (the six .tsv files next to
this script) with arithmetic vectors.

    pip install softposit
    python generate_arith.py

Each line: <operation>\t<width>\t<operand bits>...\t<result bits>, all hex; an f64 operand is its 64
bits. The gzip header carries no time stamp, so a run with the same versions writes the same bytes.
"""

import gzip
import os
import random
import struct

import softposit as sp

HERE = os.path.dirname(os.path.abspath(__file__))
COUNT = 10_000
TYPES = {8: sp.posit8, 16: sp.posit16, 32: sp.posit32}
OPERATIONS = {
    "add": lambda a, b: a + b,
    "sub": lambda a, b: a - b,
    "mul": lambda a, b: a * b,
    "div": lambda a, b: a / b,
}


def bits(p):
    return int(p.v.v)


def main():
    rng = random.Random(214)
    lines = [f"# SoftPosit {sp.__version__ if hasattr(sp, '__version__') else '0.3.4.4'} via the softposit Python package; written by generate_arith.py."]
    for width, make in TYPES.items():
        digits = width // 4
        for name, op in OPERATIONS.items():
            for _ in range(COUNT):
                a, b = rng.getrandbits(width), rng.getrandbits(width)
                r = bits(op(make(bits=a), make(bits=b)))
                lines.append(f"{name}\t{width}\t{a:0{digits}X}\t{b:0{digits}X}\t{r:0{digits}X}")
        for _ in range(COUNT):
            exponent = rng.randrange(-140, 140)
            value = (1 + rng.random()) * 2.0 ** exponent * rng.choice((1, -1))
            raw = struct.unpack("<Q", struct.pack("<d", value))[0]
            lines.append(f"from-f64\t{width}\t{raw:016X}\t{bits(make(value)):0{digits}X}")
    data = ("\n".join(lines) + "\n").encode("ascii")
    with open(os.path.join(HERE, "arith.tsv.gz"), "wb") as raw:
        with gzip.GzipFile(filename="arith.tsv", mode="wb", fileobj=raw, mtime=0) as f:
            f.write(data)
    print(f"wrote {len(lines) - 1} cases")


if __name__ == "__main__":
    main()
