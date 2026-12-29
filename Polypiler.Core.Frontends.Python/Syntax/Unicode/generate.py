import gzip, sys, os, re

ucd, out = sys.argv[1], sys.argv[2]
# The case tables are shared with the JavaScript frontend and live in Polypiler.Core.IR/String/Unicode,
# the directory the optional third argument names.
casing_out = sys.argv[3] if len(sys.argv) > 3 else out

def ranges(path, prop):
    result = []
    for line in open(os.path.join(ucd, path), encoding="utf-8"):
        line = line.split("#")[0].strip()
        if not line:
            continue
        cps, name = [part.strip() for part in line.split(";")[:2]]
        if name != prop:
            continue
        lo, _, hi = cps.partition("..")
        result.append((int(lo, 16), int(hi or lo, 16)))
    result.sort()
    merged = []
    for lo, hi in result:
        if merged and merged[-1][1] + 1 == lo:
            merged[-1] = (merged[-1][0], hi)
        else:
            merged.append((lo, hi))
    return merged

def write(name, lines, directory=None):
    data = ("\n".join(lines) + "\n").encode("utf-8")
    with open(os.path.join(directory or out, name), "wb") as f:
        with gzip.GzipFile(fileobj=f, mode="wb", mtime=0, compresslevel=9, filename="") as g:
            g.write(data)

# Names: every explicit name of DerivedName.txt but the Hangul syllables (derived by rule NR1) and the
# patterns "PREFIX-*" (rule NR2, derived from the code point), then every alias of NameAliases.txt.
names = []
patterns = []
for line in open(os.path.join(ucd, "DerivedName.txt"), encoding="utf-8"):
    line = line.split("#")[0].strip()
    if not line:
        continue
    cps, name = [part.strip() for part in line.split(";")]
    if name.endswith("*"):
        lo, _, hi = cps.partition("..")
        patterns.append("P %s %s %s" % (lo, hi or lo, name[:-1]))
    elif name.startswith("HANGUL SYLLABLE "):
        continue
    else:
        names.append("%s %s" % (cps, name))
for line in open(os.path.join(ucd, "NameAliases.txt"), encoding="utf-8"):
    line = line.split("#")[0].strip()
    if not line:
        continue
    cp, alias, _kind = [part.strip() for part in line.split(";")]
    names.append("%s %s" % (cp, alias))
write("names.txt.gz", patterns + names)

# Properties: XID_Start and XID_Continue as ranges, the canonical combining class and the decomposition
# of every code point that has one, and the code points of Full_Composition_Exclusion.
props = []
for lo, hi in ranges("DerivedCoreProperties.txt", "XID_Start"):
    props.append("S %X %X" % (lo, hi))
for lo, hi in ranges("DerivedCoreProperties.txt", "XID_Continue"):
    props.append("C %X %X" % (lo, hi))
for lo, hi in ranges("DerivedNormalizationProps.txt", "Full_Composition_Exclusion"):
    props.append("X %X %X" % (lo, hi))
for line in open(os.path.join(ucd, "UnicodeData.txt"), encoding="utf-8"):
    fields = line.rstrip("\n").split(";")
    cp, ccc, decomposition = fields[0], int(fields[3]), fields[5]
    if not decomposition and ccc == 0:
        continue
    compat = decomposition.startswith("<")
    mapping = re.sub(r"^<[^>]*> ?", "", decomposition)
    props.append("D %s %d %s %s" % (cp, ccc, "K" if compat else "C", mapping.replace(" ", ",") or "-"))

# The code points str.isprintable refuses, as ranges: those of the categories Cc, Cf, Cs, Co, Zl, Zp and
# Zs but the space, and every code point UnicodeData.txt does not assign (Cn). A "<..., First>" line and
# its "<..., Last>" line assign the range between them.
assigned = {}
first = None
for line in open(os.path.join(ucd, "UnicodeData.txt"), encoding="utf-8"):
    fields = line.rstrip("\n").split(";")
    cp, name, category = int(fields[0], 16), fields[1], fields[2]
    if name.endswith(", First>"):
        first = cp
        continue
    for point in range(first if name.endswith(", Last>") else cp, cp + 1):
        assigned[point] = category
    first = None
refused = [point for point in range(0x110000)
           if point != 0x20 and assigned.get(point, "Cn") in ("Cc", "Cf", "Cs", "Co", "Cn", "Zl", "Zp", "Zs")]
start = previous = None
for point in refused + [None]:
    if point is not None and previous is not None and point == previous + 1:
        previous = point
        continue
    if start is not None:
        props.append("N %X %X" % (start, previous))
    start = previous = point
write("properties.txt.gz", props)

# Case mappings, as CPython's Tools/unicode/makeunicodedata.py takes them: the full lower and upper
# mapping of a code point is its line of SpecialCasing.txt without a condition, else the simple
# mapping of UnicodeData.txt; its case folding is its line of CaseFolding.txt of status C or F, else the
# code point itself (a Cherokee capital folds to itself, though it has a lower mapping). Each mapping that changes the code point is written as "L", "U" or "F", the code
# point and the code points it maps to; Cased and Case_Ignorable, which the final sigma rule reads, as
# ranges "A" and "I".
simple_lower, simple_upper = {}, {}
for line in open(os.path.join(ucd, "UnicodeData.txt"), encoding="utf-8"):
    fields = line.rstrip("\n").split(";")
    cp = int(fields[0], 16)
    if fields[12]:
        simple_upper[cp] = [int(fields[12], 16)]
    if fields[13]:
        simple_lower[cp] = [int(fields[13], 16)]
full_lower, full_upper = dict(simple_lower), dict(simple_upper)
for line in open(os.path.join(ucd, "SpecialCasing.txt"), encoding="utf-8"):
    line = line.split("#")[0].strip()
    if not line:
        continue
    parts = [part.strip() for part in line.split(";")]
    if parts[4]:
        continue
    cp = int(parts[0], 16)
    full_lower[cp] = [int(x, 16) for x in parts[1].split()]
    full_upper[cp] = [int(x, 16) for x in parts[3].split()]
folding = {}
for line in open(os.path.join(ucd, "CaseFolding.txt"), encoding="utf-8"):
    line = line.split("#")[0].strip()
    if not line:
        continue
    code, status, mapping = [part.strip() for part in line.split(";")[:3]]
    if status in ("C", "F"):
        folding[int(code, 16)] = [int(x, 16) for x in mapping.split()]
casing = []
for tag, table in (("L", full_lower), ("U", full_upper)):
    for cp in sorted(table):
        if table[cp] != [cp]:
            casing.append("%s %X %s" % (tag, cp, ",".join("%X" % x for x in table[cp])))
for cp in sorted(folding):
    if folding[cp] != [cp]:
        casing.append("F %X %s" % (cp, ",".join("%X" % x for x in folding[cp])))
for lo, hi in ranges("DerivedCoreProperties.txt", "Cased"):
    casing.append("A %X %X" % (lo, hi))
for lo, hi in ranges("DerivedCoreProperties.txt", "Case_Ignorable"):
    casing.append("I %X %X" % (lo, hi))
write("casing.txt.gz", casing, casing_out)

# The General_Category Letter (Lu, Ll, Lt, Lm, Lo) as ranges "L", which the regular expressions of the
# IR read for the property escape \p{L} (ECMA-262 §22.2.2.9).
categories = []
start = previous = None
for point in [point for point in range(0x110000) if assigned.get(point, "Cn") in ("Lu", "Ll", "Lt", "Lm", "Lo")] + [None]:
    if point is not None and previous is not None and point == previous + 1:
        previous = point
        continue
    if start is not None:
        categories.append("L %X %X" % (start, previous))
    start = previous = point
write("categories.txt.gz", categories, casing_out)
print(len(names), len(patterns), len(props), len(casing), len(categories))
