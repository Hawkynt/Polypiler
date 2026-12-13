#!/usr/bin/env python3
"""Record A32 text, addresses, flow and branch targets from pinned LLVM for a corpus of words."""

import argparse
import json
from pathlib import Path
import re
import subprocess
import sys
from tempfile import TemporaryDirectory


_TRIPLE = "armv7a-unknown-linux-gnueabihf"
_MATTR = "+hwdiv-arm"
_INSTRUCTION = re.compile(r"^\s*([0-9a-f]+):\s+([0-9a-f]{8})\s+(\S.*)$")
_ENCODING = re.compile(r"^\s*(.*?)\s*@ encoding: \[(.*)\]$")
_TARGET = re.compile(r"\s0x([0-9a-f]+) <[^>]+>")
_CONDITION = r"(?:eq|ne|hs|lo|mi|pl|vs|vc|hi|ls|ge|lt|gt|le)?"
_WRITES_FIRST = re.compile(r"^(?:and|eor|sub|rsb|add|adc|sbc|rsc|orr|mov|bic|mvn|lsl|lsr|asr|ror|rrx)s?" + _CONDITION + r"$|^ldr" + _CONDITION + r"$")
_LOAD_MULTIPLE = re.compile(r"^(?:ldm(?:da|db|ib)?|pop)" + _CONDITION + r"$")


def read_corpus(path: Path) -> list[int]:
    return [int(code, 16) for line in path.read_text(encoding="utf-8").splitlines()
            if (code := line.partition("#")[0].strip())]


def assembly(words: list[int]) -> str:
    return "\n".join([".syntax unified", ".arm", ".text", ".globl fixture", "fixture:",
                      *(f".inst 0x{word:08x}" for word in words)]) + "\n"


def flow(word: int, text: str, objdump: str) -> tuple[str, int | None]:
    """The flow kind from the text and the condition field: branches by mnemonic, the PC as a destination, and the traps."""
    mnemonic, _, operands = text.partition(" ")
    # llvm-objdump prints the absolute target with its symbol, then the offset as a comment: b 0x200b4 <fixture> @ imm = #-0x8
    target = int(match[1], 16) if (match := _TARGET.search(objdump)) else None
    conditional = word >> 28 < 0b1110
    if re.fullmatch("b" + _CONDITION, mnemonic):
        return ("ConditionalJump" if mnemonic != "b" else "Jump"), target
    if re.fullmatch("bl" + _CONDITION, mnemonic) or mnemonic == "blx" and operands.startswith("#"):
        return "Call", target
    if re.fullmatch("blx" + _CONDITION, mnemonic):
        return "IndirectCall", None
    if mnemonic in ("svc", "bkpt", "udf") or re.fullmatch("svc" + _CONDITION, mnemonic):
        return "Trap", None
    if re.fullmatch("bx" + _CONDITION, mnemonic):
        return ("ConditionalJump" if mnemonic != "bx" else "Return" if operands == "lr" else "IndirectJump"), None
    first = operands.split(",")[0].strip()
    if _WRITES_FIRST.fullmatch(mnemonic) and first == "pc":
        if conditional:
            return "ConditionalJump", None
        returns = operands in ("pc, lr", "pc, [sp], #4") and mnemonic in ("mov", "ldr")
        return ("Return" if returns else "IndirectJump"), None
    if _LOAD_MULTIPLE.fullmatch(mnemonic) and re.search(r"\bpc\}", operands):
        if conditional:
            return "ConditionalJump", None
        return ("Return" if mnemonic == "pop" or mnemonic == "ldm" and operands.startswith("sp!,") else "IndirectJump"), None
    return "Sequential", None


def texts(words: list[int], scratch: Path) -> dict[int, str]:
    """llvm-mc prints the preferred disassembly with branch offsets relative to the PC, as the decoder does."""
    source = scratch / "words.txt"
    source.write_text("".join(" ".join(f"0x{(word >> shift) & 0xff:02x}" for shift in (0, 8, 16, 24)) + "\n"
                              for word in words), encoding="utf-8", newline="\n")
    listing = subprocess.run(["llvm-mc", "--disassemble", "-triple=armv7a", f"--mattr={_MATTR}", "--show-encoding", str(source)],
                             capture_output=True, text=True, check=True)
    if "warning" in listing.stderr:
        raise ValueError("llvm-mc refuses a corpus word; it belongs in a32-invalid.hex.txt:\n" + listing.stderr)
    result = {}
    for line in listing.stdout.splitlines():
        if match := _ENCODING.fullmatch(line):
            code = [int(part, 16) for part in match[2].split(",")]
            result[code[0] | code[1] << 8 | code[2] << 16 | code[3] << 24] = " ".join(match[1].split())
    return result


def observations(words: list[int], listing: str, text: dict[int, str]) -> list[dict]:
    rows = [(int(match[1], 16), int(match[2], 16), " ".join(match[3].split()))
            for line in listing.splitlines() if (match := _INSTRUCTION.fullmatch(line))]
    if [row[1] for row in rows] != words:
        raise ValueError("the image does not hold the corpus words in order")
    result = []
    for address, word, objdump in rows:
        kind, target = flow(word, text[word], objdump)
        result.append({"word": f"{word:08X}", "address": address, "text": text[word], "flow": kind, "target": target})
    return result


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("input", type=Path)
    parser.add_argument("--output", required=True, type=Path)
    args = parser.parse_args()
    words = read_corpus(args.input)
    with TemporaryDirectory(prefix="polypiler-a32-") as temporary:
        scratch = Path(temporary)
        source = scratch / "a32.s"
        image = scratch / "a32.elf"
        source.write_text(assembly(words), encoding="utf-8", newline="\n")
        subprocess.run([sys.executable, str(Path(__file__).with_name("build-fixture.py")), str(source),
                        "--triple", _TRIPLE, "--entry", "fixture", "--output", str(image)], check=True)
        listing = subprocess.check_output(["llvm-objdump", "-d", "--no-symbolize-operands", f"--mattr={_MATTR}", str(image)], text=True)
        values = observations(words, listing, texts(words, scratch))
    report = "[\n" + ",\n".join("  " + json.dumps(value) for value in values) + "\n]\n"
    args.output.write_text(report, encoding="utf-8", newline="\n")


if __name__ == "__main__":
    main()
