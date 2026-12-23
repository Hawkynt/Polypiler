"""The python oracle of the msb0 bit order of #377: 10 000 random units and placements from SplitMix64 with
the seed 162, each field read as (unit >> (size - offset - width)) & mask. It prints the count and the FNV-1a
hash of every line "size unit offset width field"; with --lines it prints the lines themselves.
PackedFieldTests computes the same lines through IrPacking.LsbOffset and ExtractBits and compares them with
python.expected."""
import sys

MASK64 = (1 << 64) - 1


def splitmix64(state):
    state = (state + 0x9E3779B97F4A7C15) & MASK64
    z = state
    z = ((z ^ (z >> 30)) * 0xBF58476D1CE4E5B9) & MASK64
    z = ((z ^ (z >> 27)) * 0x94D049BB133111EB) & MASK64
    return state, z ^ (z >> 31)


def main():
    lines = "--lines" in sys.argv[1:]
    state = 162
    digest = 0xCBF29CE484222325
    for _ in range(10000):
        state, a = splitmix64(state)
        state, b = splitmix64(state)
        size = (8, 16, 32, 64)[a & 3]
        unit = b & ((1 << size) - 1)
        width = ((a >> 8) % size) + 1
        offset = (a >> 16) % (size - width + 1)
        field = (unit >> (size - offset - width)) & ((1 << width) - 1)
        line = f"{size} {unit} {offset} {width} {field}\n"
        if lines:
            sys.stdout.write(line)
        for character in line:
            digest = ((digest ^ ord(character)) * 0x100000001B3) & MASK64
    if not lines:
        print(f"10000 {digest:016X}")


main()
