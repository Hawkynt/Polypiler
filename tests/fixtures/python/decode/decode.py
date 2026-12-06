"""bytes.decode, bytearray.decode and str(b, encoding) (#1854), each called on every int from -3 to 12.

Each int picks one byte sequence: ASCII, UTF-8 of every length, and each kind of invalid UTF-8 -
an invalid start byte, an invalid continuation, a surrogate, an overlong form, a value beyond
U+10FFFF, a sequence cut off by the end. A result is shown as its code points, a UnicodeDecodeError
as "E " and its message.
"""


def case(n: int) -> bytes:
    cases = [
        b"",
        b"plain ascii",
        b"caf\xc3\xa9",
        b"\xe2\x82\xac\xf0\x9f\x98\x80",
        b"\xff",
        b"a\xe2\x82",
        b"\xe2(\xa1",
        b"\xed\xa0\x80",
        b"\xc0\xaf",
        b"x\xe0\x9f\xbfy",
        b"\xf4\x90\x80\x80",
        b"\xf0\x8f\xbf\xbf\xf5",
        b"\xef\xbb\xbfx",
        b"\x7f\x80\xc2\x80\xdf\xbf\xe0\xa0\x80\xed\x9f\xbf\xee\x80\x80\xef\xbf\xbf\xf0\x90\x80\x80\xf4\x8f\xbf\xbf",
        b"a\xffb\xe2\x82",
        b"\xf0\x9f\x98",
    ]
    return cases[n + 3]


def points(s: str) -> str:
    return ",".join([str(ord(c)) for c in s])


def utf8_default(n: int) -> str:
    try:
        return points(case(n).decode())
    except UnicodeDecodeError as e:
        return "E " + str(e)


def utf8_strict(n: int) -> str:
    try:
        return points(case(n).decode("utf-8", "strict"))
    except UnicodeDecodeError as e:
        return "E " + str(e)


def utf8_replace(n: int) -> str:
    return points(case(n).decode("utf-8", "replace"))


def utf8_ignore(n: int) -> str:
    return points(case(n).decode(errors="ignore"))


def ascii_strict(n: int) -> str:
    try:
        return points(case(n).decode("ascii"))
    except UnicodeDecodeError as e:
        return "E " + str(e)


def ascii_replace(n: int) -> str:
    return points(case(n).decode("ascii", errors="replace"))


def ascii_ignore(n: int) -> str:
    return points(case(n).decode(encoding="ascii", errors="ignore"))


def latin1(n: int) -> str:
    return points(case(n).decode("latin-1"))


def str_of_bytes(n: int) -> str:
    try:
        return points(str(case(n), "utf-8"))
    except UnicodeDecodeError as e:
        return "E " + str(e)


def str_replace(n: int) -> str:
    return points(str(case(n), "utf-8", "replace"))


def str_keywords(n: int) -> str:
    return points(str(case(n), encoding="ascii", errors="ignore"))


def bytearray_decode(n: int) -> str:
    try:
        return points(bytearray(case(n)).decode("utf8"))
    except UnicodeDecodeError as e:
        return "E " + str(e)


def aliases(n: int) -> str:
    b = case(n)
    return "|".join([
        points(b.decode("U8", "replace")),
        points(b.decode("UTF_8", "ignore")),
        points(b.decode("cp65001", "replace")),
        points(b.decode("Latin1")),
        points(b.decode("iso-8859-1")),
        points(b.decode("ISO8859-1")),
        points(b.decode("l1")),
        points(b.decode("cp819")),
        points(b.decode("8859")),
        points(b.decode("US-ASCII", "replace")),
        points(b.decode("646", "ignore")),
    ])


def caught_as_value_error(n: int) -> str:
    try:
        return points(case(n).decode())
    except ValueError as e:
        return "V " + str(e)


def not_an_os_error(n: int) -> str:
    try:
        try:
            return points(case(n).decode("ascii"))
        except OSError:
            return "OSError"
    except UnicodeDecodeError:
        return "UnicodeDecodeError"
