"""Values as text (#1747): str(), repr() and f-strings without a format spec, each called on every int from -3 to 12.

number(n), real(n) and word(n) pick an int, a float and a str: the limits of i64 and beyond, the
exponents where repr turns from positional to scientific, the special floats, the quotes and the
escapes of repr, code points that are not printable, a lone surrogate and an astral code point.
"""


def number(n: int) -> int:
    if n == -3:
        return -(2 ** 63)
    if n == -2:
        return 2 ** 63 - 1
    if n == -1:
        return -1
    if n == 0:
        return 0
    if n == 1:
        return 2 ** 63
    if n == 2:
        return -(2 ** 64) - 1
    if n == 3:
        return 10 ** 40
    if n == 4:
        return 1000000000000000000
    if n == 5:
        return 999999999999999999
    return n * 7 - 50


def real(n: int) -> float:
    if n == -3:
        return 0.0
    if n == -2:
        return -0.0
    if n == -1:
        return 1e-05
    if n == 0:
        return 0.0001
    if n == 1:
        return 1e15
    if n == 2:
        return 1e16
    if n == 3:
        return 0.1 + 0.2
    if n == 4:
        return 5e-324
    if n == 5:
        return 1.7976931348623157e308
    if n == 6:
        return 1e308 * 10.0
    if n == 7:
        return -1e308 * 10.0
    if n == 8:
        return 1e308 * 10.0 - 1e308 * 10.0
    if n == 9:
        return -2.5e-07
    if n == 10:
        return 123456789.125
    if n == 11:
        return 9999999999999998.0
    return 1.5


def word(n: int) -> str:
    if n == -3:
        return ""
    if n == -2:
        return "'"
    if n == -1:
        return "\""
    if n == 0:
        return "'\""
    if n == 1:
        return "\t\n\r\\"
    if n == 2:
        return "\x00\x7f\x85\xa0"
    if n == 3:
        return "\u200b\ufeff\u2028"
    if n == 4:
        return "a\ud800b"
    if n == 5:
        return "\U0001F600\U000E0001"
    if n == 6:
        return "\xe9\u4e2d"
    if n == 7:
        return "it's"
    return "plain"


def str_int(n: int) -> str:
    return str(number(n))


def repr_int(n: int) -> str:
    return repr(number(n))


def str_small(n: int) -> str:
    return str(n)


def str_bool(n: int) -> str:
    return str(n > 3)


def repr_bool(n: int) -> str:
    return repr(n % 2 == 0)


def str_float(n: int) -> str:
    return str(real(n))


def repr_float(n: int) -> str:
    return repr(real(n))


def str_none(n: int) -> str:
    return str(None) + repr(None)


def str_str(n: int) -> str:
    return str(word(n))


def repr_str(n: int) -> str:
    return repr(word(n))


def f_field(n: int) -> str:
    return f"{number(n)}"


def f_mixed(n: int) -> str:
    return f"n={number(n)}, x={real(n)}, s={word(n)!r}, b={n > 3}, none={None}"


def f_conversions(n: int) -> str:
    return f"{word(n)!s}|{real(n)!r}|{n!s}|{n < 0!r}"


def f_literal(n: int) -> str:
    return f"{{n}} is {{{n}}}"


def f_text_only(n: int) -> str:
    return f"no fields"


def f_debug(n: int) -> str:
    return f"{n=}, {word(n) = }, {real(n)=!s}"


def f_nested(n: int) -> str:
    return f"{f'{n}'!r}"


def push(log: list[int], value: int) -> int:
    log.append(value)
    return value * 10 + len(log)


def f_order(n: int) -> str:
    log: list[int] = []
    text = f"{push(log, n)}-{push(log, n + 1)}"
    return text + "/" + str(len(log))
