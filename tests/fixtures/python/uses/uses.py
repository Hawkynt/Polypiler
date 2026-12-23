"""Functions without type hints that nothing calls, whose parameters are only operands against a float.

Python converts an int operand to float wherever it meets a float in + - * / // % **, so each
function computes the same for an int argument as for the float of it (#1742). The first three are
CPython 3.14's colorsys.rgb_to_yiq, one component each.
"""


def yiq_y(r, g, b):
    return 0.30*r + 0.59*g + 0.11*b


def yiq_i(r, g, b):
    y = 0.30*r + 0.59*g + 0.11*b
    return 0.74*(r-y) - 0.27*(b-y)


def yiq_q(r, g, b):
    y = 0.30*r + 0.59*g + 0.11*b
    return 0.48*(r-y) + 0.41*(b-y)


def centred(x):
    half = 0.5 * x
    return x - half


def signed(x):
    return -x * 0.25 + x / 4.0


def wrapped(x):
    return x % 1.5 + x // 0.5


def squared(x):
    return x ** 2.0 - 2.0 ** x


def clamped(x):
    v = x * 1.0
    if v < 0.0:
        v = 0.0
    if v > 8.0:
        v = 8.0
    return v
