using System.Collections.Generic;
using System.Numerics;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Python functions that step iterators (#4454), raise exceptions the library has no class for (#4455) or catch an
/// index out of range (#4456), and what CPython 3.14.10 gives for each call.
/// </summary>
internal static class GoCursorCases {

  /// <summary>The source.</summary>
  public const string Source = """
    import struct
    def count(n: int):
        for i in range(n):
            yield i + 1
    def failing(n: int):
        yield n
        raise ValueError("failed")
    def add(a: list[int], n: int) -> None:
        a.append(n)
    def rest(n: int) -> int:
        it = iter([3, 4, n, 5])
        s = next(it)
        for x in it:
            s = s * 10 + x
            if x == 4:
                break
        return (s * 10 + next(it)) * 10 + next(it, 9)
    def ended(n: int) -> str:
        it = iter([n, 1])
        r = ""
        for i in range(4):
            try:
                r += str(next(it))
            except StopIteration:
                r += "stop"
        return r
    def none(n: int) -> int:
        it = count(0)
        return next(it, n) * 10 + next(it, 7)
    def grown(n: int) -> int:
        a = [1]
        it = iter(a)
        s = 0
        for i in range(n):
            s = s * 3 + next(it, 7)
            if i % 2 == 0:
                add(a, i + 2)
        return s
    def stepped(n: int) -> int:
        a = count(n + 1)
        b = count(5)
        s = 0
        for x in a:
            s = s * 10 + x * next(b, 0)
        return s * 100 + next(b, 8)
    def held(n: int) -> int:
        it = count(n + 2)
        s = next(it)
        for x in it:
            s = s * 10 + x
        return s * 10 + next(it, 0)
    def text(n: int) -> str:
        it = iter("ab\u20acd")
        r = ""
        for i in range(n % 4):
            r += next(it) + "."
        return r + "".join([c for c in it])
    def first(n: int) -> int:
        a = [i * 3 % 7 for i in range(n)]
        return next((x for x in a if x > 4), -1)
    def thrown(n: int) -> str:
        it = failing(n)
        r = str(next(it))
        try:
            r += str(next(it))
        except ValueError as e:
            r += str(e)
        return r + str(next(it, 5))
    def raised(n: int) -> str:
        try:
            if n > 1:
                raise StopIteration("over")
            return "none"
        except StopIteration as e:
            return str(e)
    def uncaught(n: int) -> int:
        if n > 1:
            raise StopIteration("over")
        return n
    def packed(n: int) -> int:
        b = struct.pack("<IHB", n * 1000, n, 7)
        a, c, d = struct.unpack("<IHB", b)
        return a + c + d
    def short(n: int) -> str:
        try:
            return str(struct.unpack("<I", bytes([1, 2, 3, 4])[n:])[0])
        except struct.error:
            return "short"
    def index(n: int) -> int:
        a = [1, 2]
        try:
            return a[n]
        except IndexError:
            return -1
    def popped(n: int) -> str:
        a = list(range(3))
        r = ""
        for i in range(n):
            try:
                a[i - 2] += 5
                r += str(a.pop(i - 1))
            except IndexError as e:
                r += str(e)
        return r
    def keyed(n: int) -> str:
        a = [1, 2, 3]
        d = {1: 5, 2: 1}
        r = ""
        for k in range(n):
            try:
                r += str(a[d[k]])
            except KeyError:
                r += "K"
            except IndexError:
                r += "I"
        return r

    """;

  /// <summary>The calls and what CPython gives; an exception nothing catches by its message.</summary>
  public static readonly IReadOnlyList<(PrototypeCall Call, string Value)> Calls = [
    Case("rest", 0, "3405"),
    Case("rest", 1, "3415"),
    Case("rest", 3, "3435"),
    Case("rest", 4, "3445"),
    Case("ended", 0, "01stopstop"),
    Case("ended", 1, "11stopstop"),
    Case("ended", 3, "31stopstop"),
    Case("ended", 4, "41stopstop"),
    Case("none", 0, "7"),
    Case("none", 1, "17"),
    Case("none", 3, "37"),
    Case("none", 4, "47"),
    Case("grown", 0, "0"),
    Case("grown", 1, "1"),
    Case("grown", 3, "22"),
    Case("grown", 4, "73"),
    Case("stepped", 0, "102"),
    Case("stepped", 1, "1403"),
    Case("stepped", 3, "150605"),
    Case("stepped", 4, "1508508"),
    Case("held", 0, "120"),
    Case("held", 1, "1230"),
    Case("held", 3, "123450"),
    Case("held", 4, "1234560"),
    Case("text", 0, "ab\u20acd"),
    Case("text", 1, "a.b\u20acd"),
    Case("text", 3, "a.b.\u20ac.d"),
    Case("text", 4, "ab\u20acd"),
    Case("first", 0, "-1"),
    Case("first", 1, "-1"),
    Case("first", 3, "6"),
    Case("first", 4, "6"),
    Case("thrown", 0, "0failed5"),
    Case("thrown", 1, "1failed5"),
    Case("thrown", 3, "3failed5"),
    Case("thrown", 4, "4failed5"),
    Case("raised", 0, "none"),
    Case("raised", 1, "none"),
    Case("raised", 3, "over"),
    Case("raised", 4, "over"),
    Case("uncaught", 0, "0"),
    Case("uncaught", 1, "1"),
    Case("uncaught", 3, "exception: over"),
    Case("uncaught", 4, "exception: over"),
    Case("packed", 0, "7"),
    Case("packed", 1, "1008"),
    Case("packed", 3, "3010"),
    Case("packed", 4, "4011"),
    Case("short", 0, "67305985"),
    Case("short", 1, "short"),
    Case("short", 3, "short"),
    Case("short", 4, "short"),
    Case("index", 0, "1"),
    Case("index", 1, "2"),
    Case("index", 2, "-1"),
    Case("index", 3, "-1"),
    Case("index", -2, "1"),
    Case("index", -3, "-1"),
    Case("popped", 1, "2"),
    Case("popped", 3, "20pop index out of range"),
    Case("popped", 5, "20pop index out of rangelist index out of rangelist index out of range"),
    Case("keyed", 0, ""),
    Case("keyed", 1, "K"),
    Case("keyed", 2, "KI"),
    Case("keyed", 4, "KI2K")
  ];

  private static (PrototypeCall Call, string Value) Case(string method, int argument, string value) => (new PrototypeCall(method, [new BigInteger(argument)]), value);

}
