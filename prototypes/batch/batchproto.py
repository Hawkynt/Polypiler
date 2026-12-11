#!/usr/bin/env python3
"""Prototype of the spike #2232: EmitAddSub32Helper and EmitUDiv32 as IR-library helpers over limbs.

The library helpers are written once over limbs (the same carry chain and restoring division as
Polypiler.Core.IR/Helpers/Operations/Limbs.cs, at another limb width) and lowered to MS-DOS 6.22
Batch the way the DOS emitter would after O0006 inlining of the primitives and O0023 unrolling of the
fixed limb loops, in the emitter's own conventions (eight hex digit variables per 32-bit slot, SET of
the continuation PLYN / PLYN1 / PLYN2 and GOTO, the nibble tables of DosBatchEmitter.Tables.cs):

  option 1  limb = nibble; the Batch primitives are the nibble tables themselves.
  option 2  limb = byte; the Batch primitives are byte operations, each a subroutine over two
            nibble table lookups (the representation code that would stay in the backend).

The baseline is the helpers the real DOS emitter writes today (extracted from `polypiler translate
--profile dos622`). A small simulator of the Batch subset the scripts use counts executed commands,
a deterministic measure of run time, and checks every result against Python's own arithmetic.

usage: batchproto.py <baseline kernel.bat> <output folder>
"""
import os
import random
import re
import sys

HEX = "0123456789ABCDEF"
LINE_LIMIT = 127


class W:
    """A writer with the emitter's label and line conventions."""

    def __init__(self, prefix):
        self.lines = []
        self.n = 0
        self.prefix = prefix

    def label(self):
        self.n += 1
        return f"{self.prefix}{self.n:04X}"

    def line(self, text):
        assert len(text) <= LINE_LIMIT, text
        self.lines.append(text)

    def set(self, name, value):
        self.line(f"SET {name}={value}")

    def mark(self, label):
        self.line(f":{label}")

    def jump(self, label):
        self.line(f"GOTO {label}")


# --- Level 0: the nibble tables of DosBatchEmitter.Tables.cs (representation code, unchanged) ---

def tables(w, need):
    if need & {"add", "and"}:
        for x in range(16):
            w.mark(f"UH{HEX[x]}")
            w.set("ZH", str(x >> 2))
            w.set("ZL", str(x & 3))
            w.jump("%ZU%")
        for hi in range(4):
            for lo in range(4):
                w.mark(f"PK{hi}{lo}")
                w.set("PLYD", HEX[(hi << 2) | lo])
                w.jump("%PLYN%")
    if "add" in need:
        w.mark("A")
        w.set("ZU", "AU1"); w.jump("UH%ZA%")
        w.mark("AU1")
        w.set("Z1", "%ZH%"); w.set("Z2", "%ZL%"); w.set("ZU", "AU2"); w.jump("UH%ZB%")
        w.mark("AU2")
        w.set("ZU", "AA1"); w.jump("CA%Z2%%ZL%%PLYC%")
        w.mark("AA1")
        w.set("Z2", "%PLYD%"); w.set("ZU", "AA2"); w.jump("CA%Z1%%ZH%%PLYC%")
        w.mark("AA2")
        w.jump("PK%PLYD%%Z2%")
        for l in range(4):
            for r in range(4):
                for c in range(2):
                    s = l + r + c
                    w.mark(f"CA{l}{r}{c}")
                    w.set("PLYD", str(s & 3))
                    w.set("PLYC", "0" if s < 4 else "1")
                    w.jump("%ZU%")
    if "not" in need:
        for x in range(16):
            w.mark(f"N{HEX[x]}")
            w.set("PLYD", HEX[~x & 15])
            w.jump("%PLYN%")
    if "cmp" in need:
        w.mark("DC")
        w.line("IF %ZA%==%ZB% GOTO DCEQ")
        w.jump("DC%ZA%")
        for l in range(15, 0, -1):
            w.mark(f"DC{HEX[l]}")
            w.line(f"IF %ZB%=={HEX[l - 1]} GOTO DCG")
        w.mark("DC0"); w.set("PLYF", "L"); w.jump("%PLYN%")
        w.mark("DCG"); w.set("PLYF", "G"); w.jump("%PLYN%")
        w.mark("DCEQ"); w.set("PLYF", "E"); w.jump("%PLYN%")
    if "shl" in need:
        for x in range(16):
            for c in range(2):
                w.mark(f"KL{HEX[x]}{c}")
                w.set("PLYD", HEX[((x << 1) | c) & 15])
                w.set("PLYC", str((x >> 3) & 1))
                w.jump("%PLYN%")
    if "dec" in need:
        for x in range(16):
            w.mark(f"DN{HEX[x]}")
            w.set("PLYD", HEX[(x - 1) & 15])
            w.set("PLYC", "1" if x == 0 else "0")
            w.jump("%PLYN%")


# --- The primitive calls of each option ---

class Nibbles:
    """Option 1: a limb is one digit variable; a primitive is one table lookup."""
    limbs = 8
    width = 4

    def __init__(self, w):
        self.w = w

    def digits(self, slot, i):
        return [f"{slot}{HEX[i]}"]

    def add(self, dst, a, b):  # dst = a + b + PLYC, PLYC = carry out
        w = self.w
        r = w.label()
        w.set("ZA", f"%{a[0]}%"); w.set("ZB", b[0] if b[0].isalnum() and len(b[0]) == 1 else f"%{b[0]}%")
        w.set("PLYN", r); w.jump("A"); w.mark(r)
        w.set(dst[0], "%PLYD%")

    def not_(self, a):  # PLYD.. = ~a, returned as the names to read
        w = self.w
        r = w.label()
        w.set("PLYN", r); w.jump(f"N%{a[0]}%"); w.mark(r)
        w.set("PLYX0", "%PLYD%")
        return ["PLYX0"]

    def shl(self, dst):  # dst = dst << 1 | PLYC
        w = self.w
        r = w.label()
        w.set("PLYN", r); w.jump(f"KL%{dst[0]}%%PLYC%"); w.mark(r)
        w.set(dst[0], "%PLYD%")

    def cmp(self, a, b, done):  # PLYF = L/E/G of the limb; leaves to done when not equal
        w = self.w
        r = w.label()
        w.set("ZA", f"%{a[0]}%"); w.set("ZB", f"%{b[0]}%"); w.set("PLYN", r); w.jump("DC"); w.mark(r)
        w.line(f"IF NOT %PLYF%==E GOTO {done}")

    need = {"add", "not", "cmp", "shl", "dec"}

    def subroutines(self):
        return []


class Bytes:
    """Option 2: a limb is a byte, two digit variables; a primitive is a byte subroutine over two table lookups."""
    limbs = 4
    width = 8

    def __init__(self, w):
        self.w = w
        self.used = set()

    def digits(self, slot, i):  # limb i (0 = most significant) as its two digits, high first
        return [f"{slot}{HEX[2 * i]}", f"{slot}{HEX[2 * i + 1]}"]

    def call(self, name):
        w = self.w
        r = w.label()
        self.used.add(name)
        w.set("PLYN2", r); w.jump(name); w.mark(r)

    def add(self, dst, a, b):
        w = self.w
        w.set("YA1", f"%{a[0]}%"); w.set("YA0", f"%{a[1]}%")
        w.set("YB1", f"%{b[0]}%" if len(b[0]) > 1 else b[0]); w.set("YB0", f"%{b[1]}%" if len(b[1]) > 1 else b[1])
        self.call("BADD")
        w.set(dst[0], "%YR1%"); w.set(dst[1], "%YR0%")

    def not_(self, a):
        w = self.w
        w.set("YA1", f"%{a[0]}%"); w.set("YA0", f"%{a[1]}%")
        self.call("BNOT")
        return ["YR1", "YR0"]

    def shl(self, dst):
        w = self.w
        w.set("YA1", f"%{dst[0]}%"); w.set("YA0", f"%{dst[1]}%")
        self.call("BSHL")
        w.set(dst[0], "%YR1%"); w.set(dst[1], "%YR0%")

    def cmp(self, a, b, done):
        w = self.w
        w.set("YA1", f"%{a[0]}%"); w.set("YA0", f"%{a[1]}%"); w.set("YB1", f"%{b[0]}%"); w.set("YB0", f"%{b[1]}%")
        self.call("BCMP")
        w.line(f"IF NOT %PLYF%==E GOTO {done}")

    need = {"add", "not", "cmp", "shl", "dec"}

    def subroutines(self):
        """The byte primitives: representation code of the Batch backend, each two nibble lookups."""
        w = W("Y")
        if "BADD" in self.used:
            w.mark("BADD")
            for d in "0", "1":
                r = w.label()
                w.set("ZA", f"%YA{d}%"); w.set("ZB", f"%YB{d}%"); w.set("PLYN", r); w.jump("A"); w.mark(r)
                w.set(f"YR{d}", "%PLYD%")
            w.jump("%PLYN2%")
        if "BNOT" in self.used:
            w.mark("BNOT")
            for d in "0", "1":
                r = w.label()
                w.set("PLYN", r); w.jump(f"N%YA{d}%"); w.mark(r); w.set(f"YR{d}", "%PLYD%")
            w.jump("%PLYN2%")
        if "BSHL" in self.used:
            w.mark("BSHL")
            for d in "0", "1":
                r = w.label()
                w.set("PLYN", r); w.jump(f"KL%YA{d}%%PLYC%"); w.mark(r); w.set(f"YR{d}", "%PLYD%")
            w.jump("%PLYN2%")
        if "BCMP" in self.used:
            w.mark("BCMP")
            done = w.label()
            for d in "1", "0":
                r = w.label()
                w.set("ZA", f"%YA{d}%"); w.set("ZB", f"%YB{d}%"); w.set("PLYN", r); w.jump("DC"); w.mark(r)
                if d == "1":
                    w.line(f"IF NOT %PLYF%==E GOTO {done}")
            w.mark(done)
            w.jump("%PLYN2%")
        return w.lines


# --- The library helpers, written once over limbs (index 0 = most significant, as the digits are) ---

def library(opt_cls, prefix):
    w = W(prefix)
    o = opt_cls(w)
    n = o.limbs

    def limb(slot, i):
        return o.digits(slot, i)

    zero = ["0"] * (o.width // 4)

    # Add32 / Sub32: R0 = R0 +/- R1, the carry chain from the least significant limb (Limbs.cs Add64 at limb width w).
    for name, sub in (("PADD", False), ("PSUB", True)):
        w.mark(name)
        w.set("PLYC", "1" if sub else "0")
        for i in range(n - 1, -1, -1):
            right = limb("R1", i)
            if sub:
                right = o.not_(right)
            o.add(limb("R0", i), limb("R0", i), right)
        w.jump("%PLYN1%")

    # UDiv32: restoring division, R0 / R1 -> R0 quotient, R1 remainder; a zero divisor traps.
    w.mark("PUDIV")
    nz = w.label()
    w.line("IF NOT %R10%%R11%%R12%%R13%%R14%%R15%%R16%%R17%==00000000 GOTO " + nz)
    w.set("PLYTRAP", "DivideByZero")
    w.jump("%PLYN1%")
    w.mark(nz)
    for d in range(8):
        w.set(f"R4{HEX[d]}", f"%R0{HEX[d]}%")
        w.set(f"R5{HEX[d]}", f"%R1{HEX[d]}%")
        w.set(f"R2{HEX[d]}", "0")
        w.set(f"R3{HEX[d]}", "0")
    # the counter: 32 iterations, as limbs of the option (two nibbles or one byte), decremented by the library's Dec
    w.set("PLYJ", "2"); w.set("PLYK", "0")
    lp = w.label(); dn = w.label(); body = w.label()
    w.mark(lp)
    # counter == 0 -> done; else counter -= 1 (the dec table, twice for the two counter digits)
    w.line(f"IF %PLYJ%%PLYK%==00 GOTO {dn}")
    r1 = w.label(); r2 = w.label(); r3 = w.label()
    w.set("PLYN", r1); w.jump("DN%PLYK%"); w.mark(r1); w.set("PLYK", "%PLYD%")
    w.line(f"IF %PLYC%==0 GOTO {body}")
    w.set("PLYN", r2); w.jump("DN%PLYJ%"); w.mark(r2); w.set("PLYJ", "%PLYD%")
    w.mark(body)
    # (R3:R4) <<= 1, then Q <<= 1
    w.set("PLYC", "0")
    for i in range(n - 1, -1, -1):
        o.shl(limb("R4", i))
    for i in range(n - 1, -1, -1):
        o.shl(limb("R3", i))
    w.set("PLYC", "0")
    for i in range(n - 1, -1, -1):
        o.shl(limb("R2", i))
    # R3 >= R5 ?
    cmp_done = w.label(); no_sub = w.label()
    for i in range(n):
        o.cmp(limb("R3", i), limb("R5", i), cmp_done)
    w.mark(cmp_done)
    w.line(f"IF %PLYF%==L GOTO {no_sub}")
    w.set("PLYC", "1")
    for i in range(n - 1, -1, -1):
        o.add(limb("R3", i), limb("R3", i), o.not_(limb("R5", i)))
    # Q |= 1: the low limb is even after the shift, so adding one with no carry sets bit 0
    w.set("PLYC", "0")
    low = limb("R2", n - 1)
    o.add(low, low, zero[:-1] + ["1"])
    w.mark(no_sub)
    w.jump(lp)
    w.mark(dn)
    for d in range(8):
        w.set(f"R0{HEX[d]}", f"%R2{HEX[d]}%")
        w.set(f"R1{HEX[d]}", f"%R3{HEX[d]}%")
    w.jump("%PLYN1%")

    library.split = (list(w.lines), o.subroutines())
    helpers = w.lines + o.subroutines()
    t = W("T")
    tables(t, o.need)
    return helpers, t.lines


# --- The baseline: the helpers the DOS emitter writes today, cut out of a real translation ---

def baseline(kernel_bat):
    lines = open(kernel_bat, encoding="ascii").read().replace("\r\n", "\n").split("\n")
    start = None
    for i, l in enumerate(lines):
        if l in (":PUDIV", ":PADD", ":PSUB", ":PSDIV") and start is None:
            start = i
    assert start is not None, "no helper in the baseline kernel"
    body = [l for l in lines[start:] if l]
    if ":PLYTRAP" in body:  # the driver writes its own trap and end labels
        body = body[:body.index(":PLYTRAP")]
    # keep the trap label the baseline helpers jump to
    return body, []


# --- The driver: the same vectors for every variant ---

def driver(vectors, helpers, tables_):
    w = W("V")
    w.line("@ECHO OFF")
    for k, (op, a, b) in enumerate(vectors):
        ret = f"VR{k:04X}"
        for d in range(8):
            w.set(f"R0{HEX[d]}", f"{a:08X}"[d])
            w.set(f"R1{HEX[d]}", f"{b:08X}"[d])
        w.set("PLYN1", ret)
        w.jump(op)
        w.mark(ret)
        w.line("ECHO " + "".join(f"%R0{HEX[d]}%" for d in range(8)))
    w.jump("PLYEND")
    return w.lines + helpers + tables_ + [":PLYTRAP", "ECHO TRAP", "GOTO PLYEND", ":PLYEND"]


# --- A simulator of the Batch subset, counting executed commands ---

def simulate(lines, limit=50_000_000, args=(), trace=None):
    """Runs the subset of COMMAND.COM the generated scripts use; returns the echoed lines and the commands run."""
    labels = {}
    for i, l in enumerate(lines):
        if l.startswith(":"):
            labels.setdefault(l[1:].upper()[:8], i)  # MS-DOS compares the first eight characters
    env = {}
    files = {}
    out = []
    state = {"pc": 0, "executed": 0}

    def expand(text):
        r = []
        i = 0
        while i < len(text):
            c = text[i]
            if c != "%":
                r.append(c); i += 1; continue
            if text[i + 1:i + 2] == "%":
                r.append("%"); i += 2; continue
            if text[i + 1:i + 2].isdigit():
                k = int(text[i + 1])
                r.append(args[k - 1] if 0 < k <= len(args) else ""); i += 2; continue
            j = text.find("%", i + 1)
            if j < 0:
                r.append(text[i:]); break
            r.append(env.get(text[i + 1:j].upper(), "")); i = j + 1
        return "".join(r)

    def set_(body):
        name, _, value = body.partition("=")
        if value:
            env[name.upper()] = value
        else:
            env.pop(name.upper(), None)

    def run(e):
        """Runs one expanded command; returns True when it was a jump."""
        state["executed"] += 1
        if state["executed"] > limit:
            raise RuntimeError("step limit")
        e = e.lstrip("@")
        m = re.match(r'IF (NOT )?EXIST (\S+) (.*)$', e)
        if m:
            if (m.group(2).upper() in files) != bool(m.group(1)):
                return run_inner(m.group(3))
            return False
        m = re.match(r"IF (NOT )?(\S*)==(\S*) (.*)$", e)
        if m:
            if (m.group(2) == m.group(3)) != bool(m.group(1)):
                return run_inner(m.group(4))
            return False
        m = re.match(r"FOR %(\w) IN \(([^)]*)\) DO (.*)$", e)
        if m:
            var, items, body = m.groups()
            for item in items.split():
                run(body.replace("%" + var, item))
            return False
        return run_inner(e)

    def run_inner(e):
        if e.startswith("IF ") or e.startswith("FOR "):
            state["executed"] -= 1
            return run(e)
        if e.startswith("SET "):
            set_(e[4:])
        elif e.startswith("GOTO "):
            target = e[5:].strip().upper()[:8]
            if target not in labels:
                raise RuntimeError(f"label {target} not found")
            state["pc"] = labels[target] + 1
            return True
        elif e.startswith("ECHO "):
            m = re.match(r"ECHO (.*?)(>>?)(\S+)$", e)
            if m:
                name = m.group(3).upper()
                if m.group(2) == ">" or name not in files:
                    files[name] = []
                files[name].append(m.group(1))
            else:
                out.append(e[5:])
        elif e.startswith("CALL "):
            for line in files[e[5:].strip().upper()]:
                run(expand(line))
        elif e.startswith("DEL "):
            files.pop(e[4:].strip().upper(), None)
        elif e == "SHIFT":
            pass
        else:
            raise RuntimeError(f"unsupported: {e}")
        return False

    while state["pc"] < len(lines):
        l = lines[state["pc"]]
        state["pc"] += 1
        if l.startswith(":") or not l or l == "@ECHO OFF":
            continue
        if trace is not None:
            trace.append(l)
        run(expand(l))
    return out, state["executed"]


def environment_bytes(lines):
    """The bytes of the variables a script sets: name, '=', the longest value it gives, and the terminator."""
    longest = {}
    for l in lines:
        m = re.search(r"SET ([A-Z0-9_]+)=(.*)$", l)
        if m:
            n = m.group(1)
            v = m.group(2)
            size = 8 if "%" in v else len(v)
            longest[n] = max(longest.get(n, 0), size)
    return sum(len(n) + 1 + v + 1 for n, v in longest.items())


def main():
    kernel, outdir = sys.argv[1], sys.argv[2]
    os.makedirs(outdir, exist_ok=True)
    rnd = random.Random(2232)
    edge = [0, 1, 0x7FFFFFFF, 0x80000000, 0xFFFFFFFF, 0x0000FFFF, 0x00010000, 0xF0F0F0F0]
    vectors = []
    for op in ("PADD", "PSUB", "PUDIV"):
        pairs = [(a, b) for a in edge for b in edge[:4]] + [(rnd.getrandbits(32), rnd.getrandbits(32 if op != "PUDIV" else rnd.choice([4, 8, 16, 32]))) for _ in range(12)]
        for a, b in pairs:
            if op == "PUDIV" and b == 0:
                b = 7
            vectors.append((op, a, b))

    def expected(op, a, b):
        return (a + b) & 0xFFFFFFFF if op == "PADD" else (a - b) & 0xFFFFFFFF if op == "PSUB" else a // b

    base_helpers, _ = baseline(kernel)
    variants = {
        "baseline": (base_helpers, []),
        "option1-nibble": library(Nibbles, "H"),
        "option2-byte": library(Bytes, "H"),
    }
    rows = []
    for name, (helpers, tabs) in variants.items():
        script = driver(vectors, helpers, tabs)
        path = os.path.join(outdir, {"baseline": "BASE.BAT", "option1-nibble": "OPT1.BAT", "option2-byte": "OPT2.BAT"}[name])
        with open(path, "w", newline="\r\n", encoding="ascii") as f:
            f.write("\n".join(script) + "\n")
        out, executed = simulate(script)
        exp = [f"{expected(*v):08X}" for v in vectors]
        bad = sum(1 for x, y in zip(out, exp) if x != y) + abs(len(out) - len(exp))
        per_op = {}
        for op in ("PADD", "PSUB", "PUDIV"):
            only = [v for v in vectors if v[0] == op][:1]
            _, single = simulate(driver(only, helpers, tabs))
            _, empty = simulate(driver([], helpers, tabs))
            per_op[op] = single - empty
        runtime = helpers + tabs
        size = sum(len(l) + 2 for l in runtime)
        rows.append((name, len(runtime), size, max(len(l) for l in runtime), environment_bytes(runtime), executed, per_op, bad, len(vectors)))
        with open(os.path.join(outdir, name + ".expected.txt"), "w") as f:
            f.write("\n".join(exp) + "\n")

    with open(os.path.join(outdir, "measurements.md"), "w") as f:
        f.write("| Variant | Runtime lines | Runtime bytes | Longest line | Environment bytes set | Commands executed, all vectors | One add | One sub | One udiv | Wrong results |\n")
        f.write("| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |\n")
        for name, n, size, longest, envb, ex, per, bad, count in rows:
            f.write(f"| {name} | {n} | {size} | {longest} | {envb} | {ex} | {per['PADD']} | {per['PSUB']} | {per['PUDIV']} | {bad} of {count} |\n")
    print(open(os.path.join(outdir, "measurements.md")).read())


# --- The fixtures: each translated kernel with its helpers replaced by those of each option ---

TOP = (":PADD", ":PSUB", ":PUDIV")


def sections(lines, internal):
    """The blocks of a script, each from a label to the next label that is not one of its own."""
    blocks, cur = [], []
    for l in lines:
        if l.startswith(":") and not internal(l) and cur:
            blocks.append(cur)
            cur = []
        cur.append(l)
    if cur:
        blocks.append(cur)
    return blocks


def substitute(kernel, opt_cls):
    """The kernel with PADD, PSUB and PUDIV taken from the option's library, and the tables it lacks."""
    used = [t for t in TOP if t in kernel]
    if not used:
        return list(kernel)
    _, tabs = library(opt_cls, "Q")
    main_lines, subs = library.split
    lib = {b[0]: b for b in sections(main_lines, lambda l: re.match(r"^:Q[0-9A-F]{4}$", l) is not None)}
    keep = [l for b in sections(kernel, lambda l: re.match(r"^:H[0-9A-F]{5}$", l) is not None) if b[0] not in used for l in b]
    have = {l[1:].upper()[:8] for l in keep if l.startswith(":")}
    extra = [l for t in used for l in lib[t]] + subs
    # only the table families something jumps into, transitively
    blocks = [b for b in sections(tabs, lambda l: False) if b[0][1:].upper()[:8] not in have]
    families = ("UH", "PK", "CA", "AU", "AA", "A", "N", "DC", "KL", "DN")

    def family(label):
        return next(f for f in families if label.startswith(f))

    def refs(lines):
        return {f for l in lines for m in re.finditer(r"GOTO (\S+)", l) for f in families if m.group(1).startswith(f)}

    need = refs(keep + extra)
    while True:
        more = need | refs([l for b in blocks if family(b[0][1:]) in need for l in b])
        if more == need:
            break
        need = more
    extra += [l for b in blocks if family(b[0][1:]) in need for l in b]
    # before the end label, so that falling through still ends the script
    end = keep.index(":PLYEND") if ":PLYEND" in keep else len(keep)
    return keep[:end] + ["GOTO PLYEND"] + extra + keep[end:]


def fixtures(outdir, kernels):
    os.makedirs(outdir, exist_ok=True)
    rows = []
    for path in kernels:
        name = os.path.basename(os.path.dirname(path))[1:]
        kernel = [l for l in open(path, encoding="ascii").read().replace("\r\n", "\n").split("\n") if l]
        variants = {"BASE": kernel, "OPT1": substitute(kernel, Nibbles), "OPT2": substitute(kernel, Bytes)}
        results = {}
        for v, script in variants.items():
            file = os.path.join(outdir, f"{name}.{v}.BAT")
            with open(file, "w", newline="\r\n", encoding="ascii") as f:
                f.write("\n".join(script) + "\n")
            out, executed = simulate(script)
            results[v] = out
            size = sum(len(l) + 2 for l in script)
            rows.append((name, v, len(script), size, max(len(l) for l in script), environment_bytes(script), executed, " ".join(out)))
        with open(os.path.join(outdir, f"{name}.expected.txt"), "w") as f:
            f.write("\n".join(results["BASE"]) + "\n")
        assert results["OPT1"] == results["BASE"] == results["OPT2"], (name, results)
    with open(os.path.join(outdir, "fixtures.md"), "w") as f:
        f.write("| Fixture | Option | Lines | Bytes | Longest line | Environment bytes set | Commands executed | Output |\n")
        f.write("| --- | --- | ---: | ---: | ---: | ---: | ---: | --- |\n")
        for r in rows:
            f.write("| " + " | ".join(str(x) for x in r) + " |\n")
    print(open(os.path.join(outdir, "fixtures.md")).read())


if __name__ == "__main__":
    if sys.argv[1] == "fixtures":
        fixtures(sys.argv[2], sys.argv[3:])
    else:
        main()
