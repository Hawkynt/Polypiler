"""The methods of str that search, split at a separator and pad (#1824), each called on every int from -3 to 12.

text(n) picks an input for the searches: empty, without the separator, with it at either end or
twice, around code points beyond U+FFFF. lines(n) picks one for splitlines: each of Python's line
boundaries, CRLF, a boundary at the end, none. The other functions use n as a bound or a width.
"""


def text(n: int) -> str:
    if n == -3:
        return ""
    if n == -2:
        return "plain"
    if n == -1:
        return "=start"
    if n == 0:
        return "key=value"
    if n == 1:
        return "a=b=c"
    if n == 2:
        return "end="
    if n == 3:
        return "\U0001F600=\U0001F600a"
    if n == 4:
        return "=="
    if n == 5:
        return "a\u00e9=\u00e9a"
    return "banana=bandana"


def lines(n: int) -> str:
    if n == -3:
        return ""
    if n == -2:
        return "one line"
    if n == -1:
        return "a\nb\n"
    if n == 0:
        return "a\r\nb\rc\n"
    if n == 1:
        return "a\x0bb\x0cc"
    if n == 2:
        return "a\x1cb\x1dc\x1ed"
    if n == 3:
        return "a\x85b\u2028c\u2029d"
    if n == 4:
        return "\n\n"
    if n == 5:
        return "\r\r\n\n\r"
    if n == 6:
        return "\U0001F600\n\U0001F600"
    if n == 7:
        return "tab\tis\x1fnot a\x00boundary"
    return "last\r"


def find_eq(n: int) -> int:
    return text(n).find("=")


def rfind_eq(n: int) -> int:
    return text(n).rfind("=")


def find_a(n: int) -> int:
    return text(n).find("a")


def find_from(n: int) -> int:
    return "banana\U0001F600ana".find("an", n)


def rfind_from(n: int) -> int:
    return "banana\U0001F600ana".rfind("an", n)


def find_until(n: int) -> int:
    return "banana".find("a", 2, n)


def rfind_until(n: int) -> int:
    return "banana".rfind("a", 0, n)


def find_window(n: int) -> int:
    return "\U0001F600a\U0001F600a\U0001F600".find("a", n - 3, n)


def find_empty(n: int) -> int:
    return "abc".find("", n)


def rfind_empty(n: int) -> int:
    return "abc".rfind("", n)


def find_empty_window(n: int) -> int:
    return "abc".find("", n, 2)


def find_long(n: int) -> int:
    return "ab".find("abc", n)


def partition_eq(n: int) -> str:
    head, sep, tail = text(n).partition("=")
    return head + "|" + sep + "|" + tail


def rpartition_eq(n: int) -> str:
    head, sep, tail = text(n).rpartition("=")
    return head + "|" + sep + "|" + tail


def partition_word(n: int) -> str:
    return text(n).partition("an")[0] + "|" + text(n).partition("an")[-2] + "|" + text(n).partition("an")[2]


def rpartition_word(n: int) -> str:
    return text(n).rpartition("an")[0] + "|" + text(n).rpartition("an")[-2] + "|" + text(n).rpartition("an")[2]


def splitlines(n: int) -> list[str]:
    return lines(n).splitlines()


def splitlines_kept(n: int) -> list[str]:
    return lines(n).splitlines(True)


def splitlines_keyword(n: int) -> list[str]:
    return lines(n).splitlines(keepends=n > 2)


def remove_prefix(n: int) -> str:
    return text(n).removeprefix("ke")


def remove_suffix(n: int) -> str:
    return text(n).removesuffix("=")


def remove_whole(n: int) -> str:
    return text(n).removeprefix(text(n)) + "|" + text(n).removesuffix(text(n)) + "|" + text(n).removeprefix("")


def ljust(n: int) -> str:
    return "ab".ljust(n, "*")


def rjust(n: int) -> str:
    return "ab".rjust(n)


def center_odd(n: int) -> str:
    return "abc".center(n, "-")


def center_even(n: int) -> str:
    return "ab".center(n, "\u00b7")


def pad_astral(n: int) -> str:
    return "\U0001F600".ljust(n, "\U0001F601") + "|" + "x".rjust(n, "\U0001F601")


def zfill_negative(n: int) -> str:
    return "-42".zfill(n)


def zfill_positive(n: int) -> str:
    return "+7".zfill(n)


def zfill_plain(n: int) -> str:
    return text(n).zfill(6)
