"""The methods of list that sort, search and edit in place (#1831), each called on every int from -3 to 12.

sample(n) and words(n) pick the lists: the first n of ten ints, n of them clamped to 0..10, and the
first n of eight words, some of one length, so that a sort by length shows it is stable. The other
functions use n as an index, a bound or the value looked for.
"""


def sample(n: int) -> list[int]:
    return [3, 1, 4, 1, 5, 9, 2, 6, 5, 3][:max(n, 0)]


def words(n: int) -> list[str]:
    return ["pear", "fig", "Apple", "kiwi", "date", "a", "Fig", "plum"][:max(n, 0)]


def show(xs: list[int]) -> str:
    return ",".join([str(x) for x in xs])


def sort_plain(n: int) -> str:
    xs = sample(n)
    xs.sort()
    return show(xs)


def sort_reverse(n: int) -> str:
    xs = sample(n)
    xs.sort(reverse=True)
    return show(xs)


def sort_by_length(n: int) -> str:
    ws = words(n)
    ws.sort(key=lambda w: len(w))
    return ",".join(ws)


def sort_by_length_reversed(n: int) -> str:
    ws = words(n)
    ws.sort(key=lambda w: len(w), reverse=n % 2 == 0)
    return ",".join(ws)


def sort_by_tuple(n: int) -> str:
    xs = sample(n)
    xs.sort(key=lambda x: (x % 3, -x))
    return show(xs)


def sort_words(n: int) -> str:
    ws = words(n)
    ws.sort(key=None, reverse=n > 4)
    return ",".join(ws)


def sort_nested(n: int) -> str:
    rows = [sample(n), sample(n - 2)]
    rows[1].sort()
    rows[0].reverse()
    return show(rows[0]) + "|" + show(rows[1])


def reverse_list(n: int) -> str:
    xs = sample(n)
    xs.reverse()
    return show(xs)


def insert_at(n: int) -> str:
    xs = [10, 20, 30]
    xs.insert(n - 2, 99)
    return show(xs)


def insert_ends(n: int) -> str:
    xs = sample(n)
    xs.insert(-1, n)
    xs.insert(len(xs), 0)
    return show(xs)


def index_of(n: int) -> int:
    return sample(10).index(n)


def index_from(n: int) -> int:
    return [1, 2, 1, 2, 1].index(1, n)


def index_window(n: int) -> int:
    return [1, 2, 1, 2, 1].index(2, -n, n)


def index_word(n: int) -> int:
    return words(8).index(words(n)[-1] if n > 0 else "fig")


def count_of(n: int) -> int:
    return sample(10).count(n % 10)


def count_words(n: int) -> int:
    return (words(n) + words(n - 4)).count("fig")


def remove_value(n: int) -> str:
    xs = sample(10)
    xs.remove(n)
    return show(xs)


def remove_word(n: int) -> str:
    ws = words(n) + ["fig"]
    ws.remove("fig")
    return ",".join(ws)


def clear_list(n: int) -> str:
    xs = sample(n)
    xs.clear()
    xs.append(n)
    return show(xs)


def pop_at(n: int) -> str:
    xs = sample(5)
    value = xs.pop(n - 6)
    return str(value) + ":" + show(xs)


def pop_first(n: int) -> str:
    xs = sample(n)
    value = xs.pop(0)
    return str(value) + ":" + show(xs)


def pop_last(n: int) -> str:
    ws = words(n)
    return ws.pop(-1) + ":" + ",".join(ws)
