"""print (#1843): what each function writes to standard output, each called on every int from -3 to 12.

The functions return None or raise; what they wrote before is part of their outcome.
"""


def word(n: int) -> str:
    return "abcdefghij"[n % 10] * (n % 4)


def nothing(n: int) -> None:
    print()


def one(n: int) -> None:
    print(n)


def several(n: int) -> None:
    print(n, "a", 1.5 * n, None, n > 2, word(n))


def separated(n: int) -> None:
    print(n, n + 1, n + 2, sep=word(n))


def ended(n: int) -> None:
    print(n, end=word(n))
    print("|", end="")
    print("x", "y", sep="", end="\n\n")


def defaults(n: int) -> None:
    print(n, -n, sep=None, end=None)
    print(n, flush=n > 3)
    print(n, file=None)


def text(n: int) -> None:
    print("é" * n, "\t" * (n % 3), "💡" * (n % 2), "\r\n")


def floats(n: int) -> None:
    print(n / 7, 10.0 ** n, -0.0 * n, 1e16 * n, 1 / 3)


def exceptions(n: int) -> None:
    try:
        if n > 5:
            raise ValueError("big " + str(n))
        print(10 // n)
    except ZeroDivisionError as e:
        print("zero:", e)
    except ValueError as v:
        print("value:", v)


def raising(n: int) -> None:
    print("before", n)
    print(n, 12 // n, "after")


def loop(n: int) -> None:
    for i in range(n):
        print(i, end=" " if i < n - 1 else "\n")
    total = 0
    for i in range(n):
        total += i
        print("total", total, sep="=")


def separator_first(n: int) -> None:
    print(word(n), "x", sep=word(n + 1), end=word(n + 2) + "\n")


def statement_value(n: int) -> None:
    return print(n, "returned")
