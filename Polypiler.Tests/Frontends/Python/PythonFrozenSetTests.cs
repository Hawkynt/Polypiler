using NUnit.Framework;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// #1861: <c>frozenset</c> as a set nobody changes - the built-in, the hint <c>frozenset[T]</c>, every
/// operation of a set that leaves it as it is, <c>isinstance</c> by the static type, and every change
/// refused. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonFrozenSetTests {

  private const string Table = "def f(c: str) -> bool:\n    digits = frozenset('0123456789')\n    return c in digits\n";

  private const string Range = "def f(n: int) -> int:\n    s = frozenset(range(n))\n    return len(s) * 10 + int(3 in s)\n";

  /// <summary>A table of characters, the scenario of the issue: in and not in.</summary>
  [TestCase("7", "bool True")]
  [TestCase("x", "bool False")]
  public void ConstantTable_FindsItsMembers(string character, string expected)
    => Assert.That(PythonSnippet.Run(Table, "f", character), Is.EqualTo(expected));

  /// <summary>A frozenset of a range: on the boundary of the empty range and above it.</summary>
  [TestCase(4L, "int 41")]
  [TestCase(0L, "int 0")]
  public void FrozenSetOfARange_CountsAndFinds(long n, string expected)
    => Assert.That(PythonSnippet.Run(Range, "f", n), Is.EqualTo(expected));

  /// <summary>One case per operation of a set that leaves it unchanged, each with CPython's value.</summary>
  [TestCase("def f() -> int:\n    s = frozenset([3, 1, 3])\n    return len(s) * 10 + int(1 in s)\n", "int 21")]
  [TestCase("def f() -> int:\n    s: frozenset[int] = frozenset()\n    return len(s) + int(0 in s) + int(bool(s))\n", "int 0")]
  [TestCase("def f() -> int:\n    s = frozenset({3, 1, 2})\n    l = sorted(s)\n    return l[0] * 100 + l[1] * 10 + l[2] + sum(s) * 1000 + min(s) * 10000 + max(s) * 100000\n", "int 316123")]
  [TestCase("def f() -> bool:\n    return frozenset([1, 2]) == {2, 1} and {1} == frozenset([1]) and frozenset([1]) != frozenset([2])\n", "bool True")]
  [TestCase("def f() -> int:\n    s = frozenset([2, 1])\n    t = set(s)\n    t.add(5)\n    u = frozenset(t)\n    c = s.copy()\n    return len(s) * 100 + len(u) * 10 + len(c)\n", "int 232")]
  [TestCase("def f() -> int:\n    s = frozenset(x % 3 for x in range(10))\n    return len(s)\n", "int 3")]
  [TestCase("def g(xs: frozenset[int]) -> int:\n    return sum(xs) + len(xs)\n\ndef f() -> int:\n    return g(frozenset([1, 2, 3]))\n", "int 9")]
  [TestCase("def f() -> bool:\n    a = frozenset([1])\n    b = {1}\n    return isinstance(a, frozenset) and not isinstance(a, set) and isinstance(b, set) and not isinstance(b, frozenset)\n", "bool True")]
  [TestCase("def f() -> bool:\n    s = frozenset(['b', 'a'])\n    return sorted(s)[0] == 'a' and any(s) and all(s)\n", "bool True")]
  [TestCase("def f() -> int:\n    s = frozenset([1])\n    return 1 if s else 2\n", "int 1")]
  public void FrozenSet_BehavesAsInPython(string source, string expected)
    => Assert.That(PythonSnippet.Run(source, "f"), Is.EqualTo(expected));

  /// <summary>Every change to a frozenset is refused: Python has no such attribute, or raises TypeError.</summary>
  [TestCase("    s.add(2)\n", "error PLY1842: dict or set operation 'add of a frozenset' is not supported by the Python frontend, as a frozenset has no such attribute")]
  [TestCase("    s.remove(1)\n", "error PLY1842: dict or set operation 'remove of a frozenset'")]
  [TestCase("    s.discard(1)\n", "error PLY1842: dict or set operation 'discard of a frozenset'")]
  [TestCase("    s.pop()\n", "error PLY1842: dict or set operation 'pop of a frozenset'")]
  [TestCase("    s.clear()\n", "error PLY1842: dict or set operation 'clear of a frozenset'")]
  [TestCase("    s.update([2])\n", "error PLY1842: dict or set operation 'update")]
  [TestCase("    s.get(1)\n", "error PLY1842: dict or set operation 'frozenset.get' is not supported")]
  [TestCase("    s |= {2}\n", "error PLY1842: dict or set operation '| of the types frozenset[int] and set[int]'")]
  [TestCase("    for x in s:\n        pass\n", "error PLY1842: dict or set operation 'iteration over a set")]
  [TestCase("    t = frozenset([1], [2])\n", "error PLY1842: dict or set operation 'frozenset([1], [2])' is not supported")]
  [TestCase("    t = frozenset()\n", "nothing tells the type of its elements; add a type hint such as 'frozenset[int]'")]
  [TestCase("    t = {s}\n", "error PLY1842: dict or set operation 'a set of frozenset[int]' is not supported")]
  [TestCase("    t = str(s)\n", "error PLY18")]
  public void ChangeOrUnsupportedUse_IsRefused(string body, string diagnostic)
    => Assert.That(PythonSnippet.Refusals("def f() -> int:\n    s = frozenset([1])\n" + body + "    return 0\n"), Has.Some.Contains(diagnostic));

  /// <summary>A set and a frozenset stay two types: one never stands for the other.</summary>
  [TestCase("def g(xs: frozenset[int]) -> int:\n    return len(xs)\n\ndef f() -> int:\n    return g({1})\n")]
  [TestCase("def g(xs: set[int]) -> int:\n    return len(xs)\n\ndef f() -> int:\n    return g(frozenset([1]))\n")]
  [TestCase("def f(b: bool) -> int:\n    s = frozenset([1])\n    if b:\n        s = {2}\n    return len(s)\n")]
  public void SetWhereAFrozenSetIsHinted_IsRefused(string source)
    => Assert.That(PythonSnippet.Refusals(source), Is.Not.Empty);

  /// <summary>The hint <c>frozenset[T]</c> takes the elements a set takes.</summary>
  [Test]
  public void HintOfAnUnkeyableElement_IsRefused()
    => Assert.That(PythonSnippet.Refusals("def f(n: frozenset[list[int]]) -> int:\n    return 0\n"), Has.Some.Contains("the type hint 'frozenset[list[int]]' of 'n' is not supported"));

}
