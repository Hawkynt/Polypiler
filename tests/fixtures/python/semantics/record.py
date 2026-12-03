# Records what CPython computes for every operator of Python's semantics table (#1594) on every pair
# of the sample values, in the format of golden/operators.golden:
#   <operator> TAB <left label> TAB <right label, "-" for a unary operator> TAB <outcome>
# An outcome is <type name>:<repr of the value>, or E:<the class of the exception raised>:<its message>.
#
#   python3 tests/fixtures/python/semantics/record.py > tests/fixtures/python/semantics/golden/operators.golden
#
# Each sample is made anew for each operand, so two lists are never the same one. The labels and their
# order are the samples of Polypiler.Tests/Frontends/Python/PySemanticsTests.cs. Left out are the pairs
# whose outcome CPython leaves to its implementation or cannot compute in reasonable time: `is` of two
# immutable values - numbers, strings, tuples - whose identity depends on
# caching and constant folding, and an int of more than one bit raised to a
# power beyond 2**64.

samples = [
    ("None", lambda: None),
    ("True", lambda: True),
    ("False", lambda: False),
    ("0", lambda: 0),
    ("1", lambda: 1),
    ("-7", lambda: -7),
    ("3", lambda: 3),
    ("2**64", lambda: 2 ** 64),
    ("-2**70", lambda: -(2 ** 70)),
    ("0.0", lambda: 0.0),
    ("-0.0", lambda: -0.0),
    ("1.5", lambda: 1.5),
    ("-2.5", lambda: -2.5),
    ("1e16", lambda: 1e16),
    ("1e-05", lambda: 1e-05),
    ("inf", lambda: float("inf")),
    ("-inf", lambda: float("-inf")),
    ("nan", lambda: float("nan")),
    ("''", lambda: ""),
    ("'a'", lambda: "a"),
    ("'ab'", lambda: "ab"),
    ("' 12 '", lambda: " 12 "),
    ("'1.5'", lambda: "1.5"),
    ("'%s'", lambda: "%s"),
    ("\"it's\"", lambda: "it's"),
    ("[]", lambda: []),
    ("[1, 'a']", lambda: [1, "a"]),
    ("[None, 2.5]", lambda: [None, 2.5]),
    ("()", lambda: ()),
    ("(1,)", lambda: (1,)),
    ("(1, 'a')", lambda: (1, "a")),
]

binary = [
    ("+", lambda a, b: a + b),
    ("-", lambda a, b: a - b),
    ("*", lambda a, b: a * b),
    ("/", lambda a, b: a / b),
    ("//", lambda a, b: a // b),
    ("%", lambda a, b: a % b),
    ("**", lambda a, b: a ** b),
    ("&", lambda a, b: a & b),
    ("|", lambda a, b: a | b),
    ("^", lambda a, b: a ^ b),
    ("==", lambda a, b: a == b),
    ("!=", lambda a, b: a != b),
    ("<", lambda a, b: a < b),
    ("<=", lambda a, b: a <= b),
    (">", lambda a, b: a > b),
    (">=", lambda a, b: a >= b),
    ("is", lambda a, b: a is b),
]

unary = [
    ("neg", lambda a: -a),
    ("pos", lambda a: +a),
    ("~", lambda a: ~a),
    ("not", lambda a: not a),
    ("bool", lambda a: bool(a)),
    ("str", lambda a: str(a)),
    ("int", lambda a: int(a)),
    ("float", lambda a: float(a)),
]


def immutable(value):
    return type(value) in (int, float, str, tuple)


def recorded(op, a, b):
    if op == "is" and immutable(a) and immutable(b):
        return False
    if op == "**" and type(a) in (int, bool) and abs(a) > 1 and type(b) is int and b > 2 ** 63:
        return False
    return True


def outcome(run):
    try:
        value = run()
    except Exception as error:
        return f"E:{type(error).__name__}:{error}"
    return f"{type(value).__name__}:{value!r}"


def main():
    import warnings
    warnings.simplefilter("ignore")
    lines = []
    for op, run in binary:
        for left, a in samples:
            for right, b in samples:
                if recorded(op, a(), b()):
                    lines.append(f"{op}\t{left}\t{right}\t{outcome(lambda: run(a(), b()))}")
    for op, run in unary:
        for label, a in samples:
            lines.append(f"{op}\t{label}\t-\t{outcome(lambda: run(a()))}")
    print("\n".join(lines))


main()
