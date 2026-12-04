"""Module-level try statements that import (#1753), each function called on every int from -3 to 12.

The modules named _polypiler_* exist nowhere, so CPython raises ModuleNotFoundError for them and runs
the handler; fallback_local stands beside this file, so its imports succeed unless they name what it
lacks, which raises ImportError. Each function shows which statements of the try statements ran.
"""

import math


def triple(n: int) -> int:
    return 3 * n


# The accelerator idiom: a pure-Python version, then the C one where it exists.
try:
    from _polypiler_no_such_accelerator import triple
except ImportError:
    pass

try:
    import _polypiler_no_such_module
    HAVE_MODULE = True
except ImportError:
    HAVE_MODULE = False

# The statements before the import that fails stay; those after it do not run.
STEPS = 1
try:
    STEPS = STEPS * 10 + 2
    from _polypiler_missing import something
    STEPS = STEPS * 10 + 3
except ModuleNotFoundError:
    STEPS = STEPS * 10 + 4

# A name the module lacks is an ImportError that ModuleNotFoundError does not catch.
try:
    from fallback_local import absent_name
except ModuleNotFoundError:
    LOCAL_NAME = "module not found"
except ImportError:
    LOCAL_NAME = "name not found"

# An import that succeeds takes the body and the else.
try:
    from fallback_local import double, SCALE
except ImportError:
    def double(n: int) -> int:
        return n + n + 1
    SCALE = -1
else:
    TAKEN = "body"

try:
    import math as m
except ImportError:
    ROOT = -1.0
else:
    ROOT = m.sqrt(16.0)

# A handler that tries again.
try:
    from _polypiler_missing_accelerator import quadruple
except (ImportError, AttributeError):
    try:
        from _polypiler_other_missing import quadruple
    except ImportError:
        def quadruple(n: int) -> int:
            return 4 * n


def use_triple(n: int) -> int:
    return triple(n)


def use_flags(n: int) -> str:
    return str(HAVE_MODULE) + " " + str(STEPS) + " " + LOCAL_NAME + " " + TAKEN + " " + str(n)


def use_double(n: int) -> int:
    return double(n) * SCALE


def use_root(n: int) -> float:
    return ROOT + n + math.floor(0.5)


def use_quadruple(n: int) -> int:
    return quadruple(n) - n
