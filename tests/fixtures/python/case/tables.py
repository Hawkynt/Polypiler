"""What CPython maps every code point to (#1835), for the tables of the import to be compared with.

A first line "V" names the version of the Unicode Character Database the interpreter carries.
A line "L", "U" or "F" for each code point that lower, upper or casefold changes, with the code points
of its mapping; a line "S" for each code point that changes how a capital sigma next to it lowers:
three digits, 1 where the sigma takes the final form - after the code point, after it with a cased
letter before, and between a cased letter and it - for the code points that do not give 0, 0 and 1.
"""

import sys
import unicodedata

# The tables are those of the Unicode version of the interpreter.
sys.stdout.write("V %s\n" % unicodedata.unidata_version)
for point in range(0x110000):
    c = chr(point)
    for tag, mapped in (("L", c.lower()), ("U", c.upper()), ("F", c.casefold())):
        if mapped != c:
            sys.stdout.write("%s %X %s\n" % (tag, point, ",".join("%X" % ord(m) for m in mapped)))
    bits = "".join("1" if text.lower()[at] == "ς" else "0" for text, at in ((c + "Σ", -1), ("A" + c + "Σ", -1), ("AΣ" + c, 1)))
    if bits != "001":
        sys.stdout.write("S %X %s\n" % (point, bits))
