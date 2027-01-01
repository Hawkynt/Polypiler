#!/usr/bin/env python3
"""Record A64 alias text, addresses and branch targets from pinned LLVM for a corpus of words."""

import argparse
import json
from pathlib import Path
import re
import subprocess
import sys
from tempfile import TemporaryDirectory


_TRIPLE = "aarch64-unknown-linux-gnu"
_INSTRUCTION = re.compile(r"^\s*([0-9a-f]+):\s+([0-9a-f]{8})\s+(\S.*)$")
_ENCODING = re.compile(r"^\s*(.*?)\s*// encoding: \[(.*)\]$")
_TARGET = re.compile(r"0x([0-9a-f]+)(?: <[^>]+>)?$")


def read_corpus(path: Path) -> list[int]:
    return [int(code, 16) for line in path.read_text(encoding="utf-8").splitlines()
            if (code := line.partition("#")[0].strip())]


def assembly(words: list[int]) -> str:
    return "\n".join([".text", ".globl fixture", "fixture:", *(f".inst 0x{word:08x}" for word in words)]) + "\n"


def flow(text: str, objdump: str) -> tuple[str, int | None]:
    mnemonic, _, operands = text.partition(" ")
    target = int(match[1], 16) if (match := _TARGET.search(objdump)) else None
    match mnemonic:
        case "b":
            return "Jump", target
        case "bl":
            return "Call", target
        case "cbz" | "cbnz" | "tbz" | "tbnz":
            return "ConditionalJump", target
        case _ if mnemonic.startswith("b."):
            return "ConditionalJump", target
        case "br":
            return ("Return" if operands == "x30" else "IndirectJump"), None
        case "blr":
            return "IndirectCall", None
        case "ret":
            return "Return", None
        case "svc" | "brk" | "udf":
            return "Trap", None
        case _:
            return "Sequential", None


def texts(words: list[int], features: list[str], scratch: Path) -> dict[int, str]:
    """llvm-mc prints the preferred disassembly with labels relative to the instruction, as the decoder does."""
    source = scratch / "words.txt"
    source.write_text("".join(" ".join(f"0x{(word >> shift) & 0xff:02x}" for shift in (0, 8, 16, 24)) + "\n"
                              for word in words), encoding="utf-8", newline="\n")
    listing = subprocess.check_output(["llvm-mc", "--disassemble", f"--triple={_TRIPLE}", *features, "--show-encoding",
                                       str(source)], text=True)
    result = {}
    for line in listing.splitlines():
        if match := _ENCODING.fullmatch(line):
            code = [int(part, 16) for part in match[2].split(",")]
            text = re.sub(r"\s*//.*$", "", " ".join(match[1].split()))
            result[code[0] | code[1] << 8 | code[2] << 16 | code[3] << 24] = text
    return result


def observations(words: list[int], listing: str, text: dict[int, str]) -> list[dict]:
    rows = [(int(match[1], 16), int(match[2], 16), " ".join(match[3].split()))
            for line in listing.splitlines() if (match := _INSTRUCTION.fullmatch(line))]
    if [row[1] for row in rows] != words:
        raise ValueError("the image does not hold the corpus words in order")
    result = []
    for address, word, objdump in rows:
        if word not in text:
            raise ValueError(f"llvm-mc refuses the word {word:08X}; it belongs in a64-invalid.hex.txt")
        kind, target = flow(text[word], objdump)
        result.append({"word": f"{word:08X}", "address": address, "text": text[word], "flow": kind, "target": target})
    return result


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("input", type=Path)
    parser.add_argument("--output", required=True, type=Path)
    parser.add_argument("--mattr", default="+crc", help="LLVM target features")
    args = parser.parse_args()
    words = read_corpus(args.input)
    features = [f"--mattr={args.mattr}"] if args.mattr else []
    with TemporaryDirectory(prefix="polypiler-a64-") as temporary:
        scratch = Path(temporary)
        source = scratch / "a64.s"
        image = scratch / "a64.elf"
        source.write_text(assembly(words), encoding="utf-8", newline="\n")
        subprocess.run([sys.executable, str(Path(__file__).with_name("build-fixture.py")), str(source),
                        "--triple", _TRIPLE, "--entry", "fixture", "--output", str(image)], check=True)
        listing = subprocess.check_output(["llvm-objdump", "-d", "--disassemble-zeroes", "--no-symbolize-operands", *features, str(image)], text=True)
        values = observations(words, listing, texts(words, features, scratch))
    report = "[\n" + ",\n".join("  " + json.dumps(value) for value in values) + "\n]\n"
    args.output.write_text(report, encoding="utf-8", newline="\n")


if __name__ == "__main__":
    main()
