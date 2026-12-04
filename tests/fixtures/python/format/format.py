"""The format-spec mini-language (#1750), each function called on every int from -3 to 12.

The specs are data: ints(n), floats(n), more_floats(n) and strs(n) pick the n + 3rd spec of a table,
and each value_* function formats one value by it, so that every spec meets the values that tell its
rules apart - signs, zeros, rounding ties, the limits of float, inf and nan. A spec CPython refuses
for its value raises ValueError there. The f-strings and str.format calls take constant specs, nested
fields and the fields of a template.
"""


def ints(n: int) -> str:
    return "|d|5d|<8d|^9d|=+10d| d|+d|010d|,d|_d|#x|#X|_b|#o|,.2f".split("|")[n + 3]


def more_ints(n: int) -> str:
    return "e|.3e|g|.2g|%|c|x|X|o|b|#b|08x|*^12,d|-^7|z5d|,x".split("|")[n + 3]


def floats(n: int) -> str:
    return "|f|.2f|.0f|e|.3e|E|g|.3g|G|%|.1%|10.3f|<12.2e|^+12.4g|=010.1f".split("|")[n + 3]


def more_floats(n: int) -> str:
    return ",.2f|_.3f|z.1f|+.0e| .5g|#.0f|#g|.10g|.17g|.20f|.0%|08.3|.3|F|#.3e|.2d".split("|")[n + 3]


def strs(n: int) -> str:
    return "|s|10|<10|>10|^11|*^11s|.2|8.3|=10|+|d|,|#|05|\u00e9<4.1".split("|")[n + 3]


def value_int(n: int) -> str:
    return format(56789, ints(n)) + " " + format(-1234, ints(n)) + " " + format(0, ints(n))


def value_more_int(n: int) -> str:
    return format(97, more_ints(n)) + " " + format(2 ** 70, more_ints(n))


def value_negative_more_int(n: int) -> str:
    return format(-255, more_ints(n))


def value_bool(n: int) -> str:
    return format(True, ints(n)) + " " + format(False, more_ints(n))


def value_float(n: int) -> str:
    return format(1234.5678, floats(n)) + " " + format(-0.125, floats(n)) + " " + format(2.5, floats(n))


def value_float_limits(n: int) -> str:
    return format(5e-324, floats(n)) + " " + format(1.7976931348623157e308, floats(n)) + " " + format(1e16, floats(n))


def value_float_special(n: int) -> str:
    inf = 1e308 * 10.0
    return format(inf, floats(n)) + " " + format(-inf, floats(n)) + " " + format(inf - inf, floats(n)) + " " + format(-0.0, floats(n))


def value_more_float(n: int) -> str:
    return format(0.125, more_floats(n)) + " " + format(-0.04, more_floats(n)) + " " + format(123456789.0, more_floats(n))


def value_int_as_float(n: int) -> str:
    return format(7, floats(n))


def value_str(n: int) -> str:
    return format("h\u00e9llo", strs(n)) + "|" + format("", strs(n))


def value_default(n: int) -> str:
    return format(n) + " " + format(n * 0.5) + " " + format(n > 3) + " " + format(str(n))


def f_constant(n: int) -> str:
    return f"{n:+05d}|{n:#x}|{n * 0.5:.1f}|{str(n):>4}|{n * 1.1:e}|{n:_b}|{n > 2:^7}"


def f_nested(n: int) -> str:
    width = n % 7
    return f"{n:>{width}}|{1.5:.{width}f}|{n:{'+' if n % 2 else '-'}{width}d}"


def f_with_conversion(n: int) -> str:
    return f"{str(n)!r:>8}|{n * 0.25!s:<7}|"


def calls(log: list[int], value: int) -> int:
    log.append(value)
    return value


def f_order(n: int) -> str:
    log: list[int] = []
    text = f"{calls(log, n):>{calls(log, 4)}}"
    return text + "/" + str(log[0]) + str(log[1])


def template_auto(n: int) -> str:
    return "{}-{}={}".format(n, n * 0.5, str(n))


def template_index(n: int) -> str:
    return "{1}{0}{1}".format(n, n + 1)


def template_names(n: int) -> str:
    return "{a}:{b!r:>6}:{a:03d}".format(a=n, b="x")


def template_braces(n: int) -> str:
    return "{{{}}}".format(n)


def template_nested(n: int) -> str:
    return "{:>{w}}|{:.{p}f}".format(n, 2.5, w=n % 6, p=n % 3)


def template_no_fields(n: int) -> str:
    return "plain".format()
