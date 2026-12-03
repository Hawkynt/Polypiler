"""Names that hold values of several types (#1594): each a variant the semantics table computes and the shared framework types."""


def label(n: int) -> int:
    # An int or a str, told apart by what str() gives.
    x = n
    if n > 2:
        x = "many"
    return len(str(x))


def scaled(n: int) -> float:
    # An int, a float or a str; the str repeats where the numbers multiply.
    x = n
    if n % 2 == 0:
        x = n / 4
    if n > 10:
        x = "ab"
    y = x * 2
    return float(len(str(y)))


def maybe(n: int) -> bool:
    # None, an int or a str, and their truth.
    v = None
    if n > 0:
        v = n - 1
    if n > 5:
        v = ""
    return bool(v)


def compare(n: int) -> bool:
    # An int or a float compared with an int, and with itself.
    x = n
    if n < 0:
        x = n * 0.5
    return x < 3 and x == x


def mismatch(n: int) -> int:
    # A str and an int added: TypeError, as CPython raises it.
    x = n
    if n > 0:
        x = "s"
    y = x + 1
    return int(y)


def is_none(n: int) -> bool:
    # A variant compared with None by identity.
    v = None
    if n > 1:
        v = 2.5
    if n > 3:
        v = "x"
    return v is None


def choose(n: int) -> int:
    # A conditional expression of an int and a str.
    v = n if n > 0 else "neg"
    return len(str(v)) + int(v == n)


def accumulate(n: int) -> int:
    # A loop whose sum is an int until a str joins it, then a str.
    total = 0
    for i in range(n):
        total = total + i
    if n > 4:
        total = str(total) + "!"
    return len(str(total))


def negate(n: int) -> float:
    # The negation of an int or a float, and the floor of a division. x is a float from the start
    # (py-number-widened), so -x of 0 is -0.0 where CPython negates the int 0; adding 0.0 gives 0.0 for both.
    x = n
    if n > 1:
        x = n + 0.5
    return float(-x // 2) + 0.0
