"""dict.update, dict.setdefault and set.update (#1848), each called on every int from -3 to 12.

The dicts are shown with their pairs in their order, the sets sorted, so that what a function returns
shows the order update keeps and which elements a set ends with.
"""


def shown(d: dict[int, int]) -> str:
    return ",".join([str(k) + ":" + str(v) for k, v in d.items()])


def update_overlapping(n: int) -> str:
    d = {1: 10, 2: 20, 3: 30}
    d.update({3: n, n: 3 * n, 0: -1})
    return shown(d)


def update_empty(n: int) -> str:
    d = {n: n}
    e: dict[int, int] = {}
    d.update(e)
    e.update(d)
    d.update()
    return shown(d) + "|" + shown(e)


def update_itself(n: int) -> str:
    d = {k: k * k for k in range(n)}
    d.update(d)
    return shown(d)


def update_order(n: int) -> str:
    d: dict[int, int] = {}
    for k in range(n):
        d.update({(k * 7) % 5: k})
    return shown(d)


def update_strs(n: int) -> str:
    names = {"a": "x"}
    names.update({"b" * (n % 3): "y", "a": str(n)})
    return ",".join([k + "=" + v for k, v in names.items()])


def setdefault_present(n: int) -> str:
    d = {1: 1, 2: 4}
    got = d.setdefault(n % 4, n)
    return str(got) + " " + shown(d)


def setdefault_counts(n: int) -> str:
    counts: dict[int, int] = {}
    for k in range(n):
        counts.setdefault(k % 3, 0)
        counts[k % 3] += 1
    return shown(counts)


def setdefault_lists(n: int) -> str:
    groups: dict[int, list[int]] = {}
    for k in range(n):
        groups.setdefault(k % 2, []).append(k)
    return ";".join([str(k) + ":" + ",".join([str(x) for x in v]) for k, v in groups.items()])


def set_update(n: int) -> str:
    s = {1, 2}
    s.update([n, n + 1], (3, n), range(n), {9, n})
    return ",".join([str(x) for x in sorted(s)])


def set_update_sources(n: int) -> str:
    s = {"z"}
    s.update("ab" * n, {"q": 1, "r": 2}, ["w"] if n > 2 else ["v"], (str(k) for k in range(n % 3)))
    s.update(s)
    return ",".join(sorted(s))


def set_update_empty(n: int) -> str:
    s = {n}
    s.update()
    empty: list[int] = []
    none: set[int] = set()
    s.update(empty, none)
    return ",".join([str(x) for x in sorted(s)])


def dict_setdefault_raises(n: int) -> str:
    d = {1: 1}
    try:
        d.setdefault(1 // n, 2)
    except ZeroDivisionError:
        return "zero " + shown(d)
    return shown(d)
