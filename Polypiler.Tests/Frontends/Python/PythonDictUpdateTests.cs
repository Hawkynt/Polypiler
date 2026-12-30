using NUnit.Framework;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// <c>dict.update</c>, <c>dict.setdefault</c> and <c>set.update</c> (#1848) beyond the fixture: the
/// evaluation order CPython keeps and the forms the import refuses. Each expected value is CPython 3.14's.
/// </summary>
[TestFixture]
public sealed class PythonDictUpdateTests {

  [TestCase("    d = {1: 1}\n    d.update({2: n, 1: 5})\n    return d.setdefault(3, 7) + d[1] + d[2]\n", 4, "int 16")]
  [TestCase("    d = {1: 1}\n    d.update()\n    return d.setdefault(1, 9)\n", 4, "int 1")]
  [TestCase("    d = {1: 1.5}\n    return int(d.setdefault(n, 2) * 2)\n", 4, "int 4")]
  // Every argument of set.update is evaluated before the first is inserted: sorted(s) sees the set as it was.
  [TestCase("    s = {n}\n    s.update([n + 1], sorted(s), [len(s)])\n    return len(s) * 10 + sum(sorted(s))\n", 5, "int 42")]
  [TestCase("    s = {n}\n    s.update(s, s)\n    return len(s)\n", 5, "int 1")]
  [TestCase("    s = {1}\n    s.update([n, True])\n    return len(s)\n", 5, "int 2")]
  public void TheResult_IsCPythons(string body, long n, string expected)
    => Assert.That(PythonSnippet.Run("def f(n: int) -> int:\n" + body, "f", n), Is.EqualTo(expected));

  [TestCase("    d = {1: 1}\n    d.update([(2, n)])\n", "dict or set operation 'update from a value of the type list[tuple[int, int]] into a dict[int, int]' is not supported by the Python frontend; a dict of the same types is imported")]
  [TestCase("    d = {1: 1}\n    d.update({1: 'a'})\n", "dict or set operation 'update from a value of the type dict[int, str] into a dict[int, int]' is not supported by the Python frontend")]
  [TestCase("    d = {1: 1}\n    d.update({2: 2}, {3: 3})\n", "dict or set operation 'dict.update' is not supported by the Python frontend with these arguments")]
  [TestCase("    d = {1: 1}\n    d.update(a=1)\n", "dict or set operation 'update with keyword arguments' is not supported")]
  [TestCase("    d = {1: 1}\n    d.setdefault(2)\n", "dict or set operation 'dict.setdefault' is not supported by the Python frontend with these arguments")]
  [TestCase("    d = {1: 1}\n    d.setdefault(2, 'a')\n", "dict or set operation 'setdefault with a default of the type str into a dict of int values' is not supported")]
  [TestCase("    s = {1}\n    s.update(['a'])\n", "dict or set operation 'update with elements of the type str into a set of int' is not supported")]
  [TestCase("    s = {1}\n    s.update(n)\n", "of the type int is not supported")]
  public void FormsOutsideTheSubset_AreRefused(string body, string diagnostic)
    => Assert.That(PythonSnippet.Refusals("def f(n: int) -> None:\n" + body), Has.Some.Contains(diagnostic));

}
