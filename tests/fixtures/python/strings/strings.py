"""The methods of str the frontend takes (#1743), each called on every int from -3 to 12.

text(n) picks an input: empty, white space only, Python's own white space (U+001C, U+0085, U+3000,
U+2028), what is not white space (U+200B, U+FEFF), a code point beyond U+FFFF and a lone surrogate.
The other functions use n as the input, a maxsplit, a count or a bound.
"""


def text(n: int) -> str:
    if n == -3:
        return ""
    if n == -2:
        return "  "
    if n == -1:
        return " a  b\x1cc  "
    if n == 0:
        return "a,b,,c"
    if n == 1:
        return "\x85x\u3000y\u2028"
    if n == 2:
        return "xxaxx"
    if n == 3:
        return "\U0001F600x\U0001F600"
    if n == 4:
        return "aaa"
    if n == 5:
        return "\u200b a \ufeff"
    if n == 6:
        return ",a,"
    if n == 7:
        return "a\tb\nc\rd\x0be\x0cf"
    if n == 8:
        return "ab"
    if n == 9:
        return "a\u00a0b\u1680c"
    if n == 10:
        return "x\ud83dy"
    if n == 11:
        return "a, b, c"
    return "  lead and trail  "


def split_space(n: int) -> list[str]:
    return text(n).split()


def split_space_once(n: int) -> list[str]:
    return text(n).split(None, 1)


def rsplit_space_once(n: int) -> list[str]:
    return text(n).rsplit(None, 1)


def split_space_max(n: int) -> list[str]:
    return " a  b c  d ".split(maxsplit=n)


def rsplit_space_max(n: int) -> list[str]:
    return " a  b c  d ".rsplit(None, n)


def split_comma(n: int) -> list[str]:
    return text(n).split(",")


def split_comma_max(n: int) -> list[str]:
    return "a,b,,c".split(",", n)


def rsplit_comma_max(n: int) -> list[str]:
    return "a,b,,c".rsplit(sep=",", maxsplit=n)


def rsplit_long_separator(n: int) -> list[str]:
    return text(n).rsplit("a,")


def split_empty_separator(n: int) -> list[str]:
    return text(n).split("")


def join_split(n: int) -> str:
    return "-".join(text(n).split())


def join_tuple(n: int) -> str:
    return text(n).join(("a", "b", "c"))


def join_nothing(n: int) -> str:
    parts: list[str] = []
    return text(n).join(parts)


def replace_all(n: int) -> str:
    return text(n).replace("a", "<>")


def replace_count(n: int) -> str:
    return "aaaa".replace("a", "b", n)


def replace_empty(n: int) -> str:
    return "ab".replace("", "-", n)


def replace_empty_text(n: int) -> str:
    return text(n).replace("", "|")


def strip_space(n: int) -> str:
    return text(n).strip()


def lstrip_space(n: int) -> str:
    return text(n).lstrip()


def rstrip_space(n: int) -> str:
    return text(n).rstrip(None)


def strip_chars(n: int) -> str:
    return text(n).strip("x\U0001F600,")


def lstrip_chars(n: int) -> str:
    return text(n).lstrip("ax")


def rstrip_chars(n: int) -> str:
    return text(n).rstrip("\ud83dy")


def starts(n: int) -> bool:
    return text(n).startswith("a")


def starts_at(n: int) -> bool:
    return "abcab".startswith("ab", n)


def starts_empty_within(n: int) -> bool:
    return "abc".startswith("", n, n + 1)


def ends_before(n: int) -> bool:
    return "abcab".endswith("ab", 0, n)


def ends_from(n: int) -> bool:
    return "abcab".endswith("b", n, None)


def starts_any(n: int) -> bool:
    return text(n).startswith(("x", "a", "\U0001F600"))


def ends_any(n: int) -> bool:
    return text(n).endswith((",", "x\U0001F600"))


def starts_beyond_bmp(n: int) -> bool:
    return "\U0001F600ab".startswith("a", n)
