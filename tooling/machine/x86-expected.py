#!/usr/bin/env python3
"""Record Intel syntax and instruction boundaries from pinned LLVM for a protected32 corpus."""

import argparse
import json
from pathlib import Path
import re
import subprocess
import sys
from tempfile import TemporaryDirectory


_TRIPLE = "i386-unknown-linux-gnu"
_HEADER = re.compile(r"^[0-9a-f]+ <fixture_(\d+)>:$")
_INSTRUCTION = re.compile(r"^\s*([0-9a-f]+):\s+((?:[0-9a-f]{2} )*[0-9a-f]{2})\s+(\S.*)$")


def read_corpus(path: Path) -> list[bytes]:
    return [bytes.fromhex(code) for line in path.read_text(encoding="utf-8").splitlines()
            if (code := line.partition("#")[0].strip())]


def assembly(rows: list[bytes]) -> str:
    text = [".text", ".globl fixture_0"]
    for index, row in enumerate(rows):
        label = f"fixture_{index}"
        encoded = ", ".join(f"0x{byte:02x}" for byte in row)
        text.extend([f".type {label},@function", f"{label}:", ".byte " + encoded, f".size {label}, .-{label}"])
    return "\n".join(text) + "\n"


def flow(text: str) -> tuple[str, int | None]:
    mnemonic, _, operand = text.partition(" ")
    match mnemonic:
        case "jmp" | "call":
            direct = operand.startswith("0x")
            kind = {"jmp": "Jump", "call": "Call"}
            indirect = {"jmp": "IndirectJump", "call": "IndirectCall"}
            return (kind[mnemonic], int(operand, 16)) if direct else (indirect[mnemonic], None)
        case "ljmp":
            return "IndirectJump", None
        case "lcall":
            return "IndirectCall", None
        case "ret" | "retf":
            return "Return", None
        case "int" | "int3" | "into" | "ud2" | "hlt" | "cli" | "sti" | "sysenter":
            return "Trap", None
        case _ if mnemonic.startswith(("j", "loop")):
            return "ConditionalJump", int(operand, 16)
        case _:
            return "Sequential", None


def observations(rows: list[bytes], listing: str) -> list[dict]:
    instructions: dict[int, list[tuple[int, bytes, str]]] = {}
    index = None
    for line in listing.splitlines():
        if label := _HEADER.fullmatch(line):
            index = int(label[1])
            instructions[index] = []
        elif index is not None and (instruction := _INSTRUCTION.fullmatch(line)):
            text = re.sub(r"\s*<[^>]+>$", "", instruction[3])
            instructions[index].append((int(instruction[1], 16), bytes.fromhex(instruction[2]), " ".join(text.split())))

    result = []
    for index, row in enumerate(rows):
        parts = instructions[index]
        if b"".join(item[1] for item in parts) != row:
            raise ValueError(f"fixture {index} does not cover the input bytes {row.hex(' ')}")
        # LLVM prints the lock prefix as a standalone row in its x86 disassembly.
        if len(parts) not in (1, 2) or len(parts) == 2 and parts[0][2] != "lock":
            raise ValueError(f"fixture {index} contains more than one instruction: {parts}")
        text = " ".join(part[2] for part in parts)
        kind, target = flow(text)
        result.append({"bytes": row.hex(" ").upper(), "address": parts[0][0], "length": len(row),
                       "text": text, "flow": kind, "target": target})
    return result


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("input", type=Path)
    parser.add_argument("--output", required=True, type=Path)
    parser.add_argument("--image", type=Path)
    parser.add_argument("--mattr", help="LLVM target features, e.g. +popcnt,+lzcnt,+bmi,+bmi2,+movbe")
    args = parser.parse_args()
    rows = read_corpus(args.input)
    with TemporaryDirectory(prefix="polypiler-x86-") as temporary:
        source = Path(temporary, "core.s")
        image = args.image or Path(temporary, "core.elf")
        source.write_text(assembly(rows), encoding="utf-8", newline="\n")
        subprocess.run([sys.executable, str(Path(__file__).with_name("build-fixture.py")), str(source),
                        "--triple", _TRIPLE, "--entry", "fixture_0", "--output", str(image)], check=True)
        features = [f"--mattr={args.mattr}"] if args.mattr else []
        listing = subprocess.check_output(["llvm-objdump", "-d", "--disassemble-zeroes", "--x86-asm-syntax=intel",
                                           "--no-symbolize-operands", *features, str(image)], text=True)
    values = observations(rows, listing)
    report = "[\n" + ",\n".join("  " + json.dumps(value) for value in values) + "\n]\n"
    args.output.write_text(report, encoding="utf-8", newline="\n")


if __name__ == "__main__":
    main()
