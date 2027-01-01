#!/usr/bin/env python3
"""Records NASM's verdict on every assembler fixture (#1684).

Each `*.asm` file under tests/fixtures/x86-asm is assembled with `nasm -f bin -Xvc -Werror`, the
flat-binary output the x86 assembler frontend is checked against; the verdict is whether NASM
accepts it and, where it refuses, the line and message of its first error. The table is
tests/fixtures/x86-asm/verdicts.json, a sealed golden; the differential test runs this script again
and compares. Listings (`*.lst`) are not NASM input and are left out.

usage: nasm-verdicts.py <fixture directory> [--output <file>]
"""
import json
import os
import re
import subprocess
import sys
import tempfile

ERROR = re.compile(r"^(?P<file>.+?)(?:\((?P<line>\d+)\))? : (?:error|panic|fatal)?:?\s*(?P<message>.*)$")


def verdict(path):
    with tempfile.TemporaryDirectory() as scratch:
        result = subprocess.run(["nasm", "-f", "bin", "-Xvc", "-Werror", os.path.basename(path), "-o", os.path.join(scratch, "out.bin")],
                                capture_output=True, text=True, cwd=os.path.dirname(path))
    if result.returncode == 0:
        return {"accepted": True}
    for text in (result.stderr + result.stdout).splitlines():
        text = text.removeprefix("panic: ")
        match = ERROR.match(text)
        if match and match.group("line"):
            return {"accepted": False, "line": int(match.group("line")), "message": match.group("message").strip()}
    return {"accepted": False, "line": None, "message": result.stderr.strip()}


def main(arguments):
    root = arguments[0]
    output = arguments[arguments.index("--output") + 1] if "--output" in arguments else os.path.join(root, "verdicts.json")
    table = {}
    for folder in sorted(os.listdir(root)):
        directory = os.path.join(root, folder)
        if not os.path.isdir(directory) or folder == "golden":
            continue
        for name in sorted(os.listdir(directory)):
            if name.endswith(".asm"):
                table[f"{folder}/{name}"] = verdict(os.path.join(directory, name))
    with open(output, "w", encoding="utf-8", newline="\n") as stream:
        json.dump(table, stream, indent=2, sort_keys=True)
        stream.write("\n")


if __name__ == "__main__":
    main(sys.argv[1:])
