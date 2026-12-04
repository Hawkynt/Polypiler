"""The with statement over context managers of the module (#1758), each function called on every int from -3 to 12.

The managers append each call of __enter__ and __exit__ to a log, with the exception __exit__ is
given, so the order of the calls and their arguments show in what each function returns. The
blocks leave by their end, by return, break, continue and by an exception, which __exit__
suppresses or passes on.
"""


class Tracked:
    def __init__(self, log: list[str], name: str, suppress: int) -> None:
        self.log = log
        self.name = name
        self.suppress = suppress

    def __enter__(self) -> "Tracked":
        self.log.append("enter " + self.name)
        return self

    def __exit__(self, exc_type, exc, tb) -> int:
        if exc_type is None:
            self.log.append("exit " + self.name)
        else:
            self.log.append("exit " + self.name + " " + str(exc))
        return self.suppress


class Closing:
    def __init__(self, log: list[str]) -> None:
        self.log = log

    def __enter__(self) -> int:
        self.log.append("open")
        return len(self.log)

    def __exit__(self, *args) -> None:
        self.log.append("close")


class Failing:
    def __init__(self, log: list[str], where: str) -> None:
        self.log = log
        self.where = where

    def __enter__(self) -> "Failing":
        if self.where == "enter":
            raise KeyError("enter")
        return self

    def __exit__(self, exc_type, exc, tb) -> bool:
        self.log.append("exit failing")
        if self.where == "exit":
            raise ValueError("exit")
        return False


def joined(log: list[str]) -> str:
    return "|".join(log)


def normal(n: int) -> str:
    log: list[str] = []
    with Tracked(log, "a", 0) as t:
        log.append("body " + t.name + str(n))
    return joined(log)


def raises(n: int) -> str:
    log: list[str] = []
    with Tracked(log, "a", n % 3):
        log.append("body")
        if n % 2 == 0:
            raise ValueError("even " + str(n))
        log.append("odd")
    log.append("after")
    return joined(log)


def returning(log: list[str], n: int) -> str:
    with Tracked(log, "r", 0) as t:
        if n > 4:
            return t.name + str(len(log))
        log.append("stay")
    return "end"


def returns(n: int) -> str:
    log: list[str] = []
    result = returning(log, n)
    return result + ":" + joined(log)


def loops(n: int) -> str:
    log: list[str] = []
    for i in range(4):
        with Tracked(log, str(i), 0):
            if i == n % 5:
                break
            if i % 2 == 1:
                continue
            log.append("even")
    return joined(log)


def nested(n: int) -> str:
    log: list[str] = []
    with Tracked(log, "outer", 1):
        with Tracked(log, "inner", 0), Tracked(log, "second", n % 2):
            if n > 0:
                raise IndexError("deep")
            log.append("shallow")
        log.append("between")
    return joined(log)


def closing(n: int) -> str:
    log: list[str] = []
    with Closing(log) as size:
        log.append(str(size + n))
    return joined(log)


def failing(n: int) -> str:
    log: list[str] = []
    where = "enter" if n % 3 == 0 else "exit" if n % 3 == 1 else "none"
    try:
        with Tracked(log, "a", 0), Failing(log, where):
            log.append("body")
            if n > 6:
                raise KeyError("body")
    except KeyError as e:
        log.append("caught key " + str(e))
    except ValueError as v:
        log.append("caught value " + str(v))
    return joined(log)


def target_after(n: int) -> str:
    log: list[str] = []
    with Tracked(log, "kept", 0) as t:
        pass
    return t.name + " " + str(len(log)) + " " + str(n)
