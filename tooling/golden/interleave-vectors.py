#!/usr/bin/env python3
# SPDX-License-Identifier: MIT
"""Writes tests/fixtures/intrinsics/permute/interleave.vectors.json (#102).

The values are those of the definition of Warren, Hacker's Delight, 2nd ed., section 7-2, as the
issue states it, computed group by group on Python integers: group 2j of Interleave[g](a, b) is
group j of a, group 2j+1 group j of b; Deinterleave[g](x) is the pair (a, b) with
Interleave[g](a, b) = x. Every operation, operand width and admissible group size gets the same
five inputs: zeros, a all ones, b all ones, the alternating patterns, and two draws of
random.Random(257).
"""
import json
import random
import sys


def interleave(a, b, width, group):
    ones = (1 << group) - 1
    result = 0
    for j in range(width // group):
        result |= ((a >> (j * group)) & ones) << (2 * j * group)
        result |= ((b >> (j * group)) & ones) << ((2 * j + 1) * group)
    return result


def deinterleave(x, width, group):
    ones = (1 << group) - 1
    a = b = 0
    for j in range(width // group):
        a |= ((x >> (2 * j * group)) & ones) << (j * group)
        b |= ((x >> ((2 * j + 1) * group)) & ones) << (j * group)
    return a, b


def hexa(value, bits):
    return "0x%0*X" % (bits // 4, value)


def main(path):
    generator = random.Random(257)
    vectors = []
    for width in (8, 16, 32):
        full = (1 << width) - 1
        for group in (1, 2, 4, 8, 16, 32):
            if group > width or width % group:
                continue
            pairs = [(0, 0), (full, 0), (0, full), (0x5555555555555555 & full, 0xAAAAAAAAAAAAAAAA & full)]
            pairs += [(generator.getrandbits(width), generator.getrandbits(width)) for _ in range(2)]
            for index, (a, b) in enumerate(pairs):
                x = interleave(a, b, width, group)
                assert deinterleave(x, width, group) == (a, b)
                forms = [("Interleave", group)] + ([("PairwiseInterleave", None)] if group == 2 else [])
                for op, attribute in forms:
                    args = [hexa(a, width), hexa(b, width)] + ([attribute] if attribute else [])
                    vectors.append({"name": f"{op}.u{width}{f'[g={group}]' if attribute else ''}#{index}",
                                    "input": {"args": args}, "expected": {"value": hexa(x, 2 * width)}})
                forms = [("Deinterleave", group)] + ([("PairwiseDeinterleave", None)] if group == 2 else [])
                for op, attribute in forms:
                    args = [hexa(x, 2 * width)] + ([attribute] if attribute else [])
                    vectors.append({"name": f"{op}.u{2 * width}{f'[g={group}]' if attribute else ''}#{index}",
                                    "input": {"args": args}, "expected": {"value": [hexa(a, width), hexa(b, width)]}})
    document = {
        "schema": 1,
        "fixture": "intrinsics-permute-interleave",
        "provenance": {
            "kind": "published",
            "source": "H. S. Warren, Hacker's Delight, 2nd ed., section 7-2, shuffling bits, with a supplying the even groups",
            "detail": "tooling/golden/interleave-vectors.py: a group-by-group loop on Python integers; the operand type of a name is that of the IR form, a deinterleave gives the pair (even groups, odd groups); inputs are zeros, all ones on one side, the alternating patterns and two draws of random.Random(257)",
            "generatedBy": "python"
        },
        "vectors": vectors,
    }
    with open(path, "w", encoding="utf-8", newline="\n") as output:
        json.dump(document, output, indent=2)
        output.write("\n")


if __name__ == "__main__":
    main(sys.argv[1])
