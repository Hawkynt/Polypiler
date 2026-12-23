# The Python twin of the encoded strings of #379: a str is a sequence of code points, so its length,
# its indices and its order are those of scalars; bytes.decode() checks UTF-8 and ASCII and replaces each
# maximal subpart with U+FFFD under errors="replace"; Latin-1 decodes every byte. One line per outcome;
# python.expected is what CPython printed. Byte strings are written in upper-case hexadecimal without
# separators, "-" for the empty one.


def hexed(data):
    return data.hex().upper() if data else "-"


def sign(left, right):
    return (left > right) - (left < right)


TEXTS = ["", "a", "ab", "abc", "né", "\U0001f600", "a\U0001f600b", "～", "\u007f\u0080", "߿",
         "ࠀ", "￿", "\U00010000", "\U0010ffff"]
MALFORMED = [b"\x6e\xc3\x28", b"\xc3\x28", b"\xc0\x80", b"\xe0\x80\x80", b"\xed\xa0\x80", b"\xf4\x90\x80\x80",
             b"\xf0\x9f\x98", b"\x80", b"\xff", b"\xe1\x80", b"\xf5\x80",
             b"\x61\xf1\x80\x80\xe1\x80\xc2\x62\x80\x63\x80\xbf\x64", b"\xf0\x9f\x98\x80"]
LATIN1 = [b"", b"A", b"\xe9", b"\xff\x00"]
ASCII = [b"", b"abc", b"\x7f", b"a\x80", b"\xff"]

for text in TEXTS:
    h = hexed(text.encode("utf-8"))
    print(f"len scalar {h} {len(text)}")
    for index, scalar in enumerate(text):
        print(f"at scalar {h} {index} {ord(scalar):X}")
    for other in TEXTS:
        print(f"cmp {h} {hexed(other.encode('utf-8'))} {sign(text, other)}")

for data in MALFORMED:
    h = hexed(data)
    try:
        data.decode("utf-8")
        print(f"validate {h} ok")
    except UnicodeDecodeError:
        print(f"validate {h} trap")
    print(f"lossy {h} {hexed(data.decode('utf-8', 'replace').encode('utf-8'))}")

for data in LATIN1:
    h = hexed(data)
    text = data.decode("latin-1")
    print(f"latin1 len {h} {len(text)}")
    for index, scalar in enumerate(text):
        print(f"latin1 at {h} {index} {ord(scalar):X}")

for data in ASCII:
    h = hexed(data)
    try:
        data.decode("ascii")
        print(f"ascii validate {h} ok")
    except UnicodeDecodeError:
        print(f"ascii validate {h} trap")
