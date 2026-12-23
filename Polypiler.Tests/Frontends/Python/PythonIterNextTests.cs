using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Precomputed.Support;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// #1870: <c>iter(x)</c> as a cursor of the IR, <c>next(it)</c> and <c>next(it, default)</c> stepping it,
/// a <c>for</c> and the built-ins taking the values still ahead, and <c>StopIteration</c> at the end.
/// Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonIterNextTests {

  private const string Head = "def f() -> int:\n    xs = [3, 1, 2]\n    it = iter(xs)\n    head = next(it)\n    return head * 100 + sum(it)\n";

  private const string Generator = "def g(n: int):\n    i = 0\n    while i < n:\n        yield i * i\n        i += 1\n\ndef f() -> int:\n    it = g(4)\n    a = next(it)\n    b = next(it)\n    return a * 100 + b * 10 + len(list(it))\n";

  private const string Ended = "def f() -> int:\n    it = iter([1])\n    next(it)\n    try:\n        next(it)\n    except StopIteration:\n        return 7\n    return 0\n";

  private const string UsedUpOnce = "def f() -> int:\n    m = map(lambda x: x * 2, range(3))\n    z = zip(range(3), [4, 5, 6])\n    g = (x * 3 for x in range(3) if x > 0)\n    a = len(list(m)) * 1000 + len(list(z)) * 100 + sum(g)\n    return a * 10 + len(list(m)) + len(list(z)) + sum(g) + sum(map(lambda x: x, range(3)))\n";

  private const string BreakLeaves = "def f() -> int:\n    it = iter([1, 2, 3])\n    for x in it:\n        if x == 2:\n            break\n    return next(it)\n";

  /// <summary>The scenario of the issue: reading ahead by one, then the rest.</summary>
  [Test]
  public void ReadingAheadByOne_LeavesTheRest()
    => Assert.That(PythonSnippet.Run(Head, "f"), Is.EqualTo("int 303"));

  /// <summary>One case per source and per step, each with CPython's value.</summary>
  [TestCase(Ended, "int 7")]
  [TestCase("def f() -> int:\n    it = iter([5])\n    a = next(it, -1)\n    b = next(it, -1)\n    return a * 10 + b\n", "int 49")]
  [TestCase(BreakLeaves, "int 3")]
  [TestCase("def f() -> str:\n    it = iter('héllo')\n    a = next(it)\n    return a + ''.join(list(it))\n", "String héllo")]
  [TestCase("def f() -> int:\n    it = iter(range(5))\n    next(it)\n    return sum(it)\n", "int 10")]
  [TestCase("def f() -> int:\n    r = range(3)\n    it = iter(r)\n    return next(it) * 100 + sum(r) * 10 + len(list(r))\n", "int 33")]
  [TestCase(Generator, "int 12")]
  [TestCase("def f() -> int:\n    d = {'a': 1, 'b': 2}\n    it = iter(d)\n    return len(next(it)) + len(list(it))\n", "int 2")]
  [TestCase("def f() -> str:\n    it = iter(['x', 'y'])\n    next(it)\n    return next(it, 'none') + next(it, 'none')\n", "String ynone")]
  [TestCase("def f() -> int:\n    it = iter([4, 5])\n    it2 = iter(it)\n    next(it2)\n    return next(it)\n", "int 5")]
  [TestCase("def f() -> int:\n    it = iter([1, 2])\n    n = 0\n    try:\n        while True:\n            n = n * 10 + next(it)\n    except StopIteration:\n        pass\n    return n\n", "int 12")]
  [TestCase("def f() -> int:\n    it = iter([1])\n    next(it)\n    try:\n        next(it)\n    except Exception as e:\n        return 1 if isinstance(e, StopIteration) else 2\n    return 0\n", "int 1")]
  [TestCase("def f() -> int:\n    it = iter([1])\n    next(it)\n    try:\n        next(it)\n    except StopIteration as e:\n        return len(str(e))\n    return 9\n", "int 0")]
  [TestCase("def f() -> int:\n    it = iter([1])\n    next(it)\n    next(it)\n    return 0\n", "raise StopIteration")]
  [TestCase("def f() -> int:\n    return next(map(lambda x: x * 2, [3, 4]))\n", "int 6")]
  [TestCase("def f() -> int:\n    return next(reversed([1, 2]))\n", "int 2")]
  [TestCase("def f() -> int:\n    m = map(lambda x: x * 2, [3, 4])\n    a = next(m)\n    b = next(m)\n    return a * 10 + b\n", "int 68")]
  [TestCase("def f() -> int:\n    r = reversed([1, 2, 3])\n    next(r)\n    return next(r)\n", "int 2")]
  [TestCase("def f() -> int:\n    e = enumerate([5, 6])\n    next(e)\n    return next(e)[1]\n", "int 6")]
  [TestCase("def f() -> int:\n    z = zip([1, 2], [3, 4])\n    next(z)\n    return next(z)[0]\n", "int 2")]
  [TestCase("def f() -> int:\n    g = (x * 2 for x in [1, 2])\n    next(g)\n    return next(g)\n", "int 4")]
  [TestCase("def f() -> int:\n    m = filter(lambda x: x > 1, [1, 2, 3])\n    next(m)\n    return next(m)\n", "int 3")]
  public void IterAndNext_BehaveAsInPython(string source, string expected)
    => Assert.That(PythonSnippet.Run(source, "f"), Is.EqualTo(expected));

  /// <summary>
  /// A range starts anew on every enumeration, but map, filter, zip, enumerate and a generator
  /// expression over it are iterators: held and read twice, the second read finds them used up.
  /// </summary>
  [TestCase("def f() -> int:\n    m = map(lambda x: x * 2, range(3))\n    a = len(list(m))\n    return a * 10 + len(list(m))\n", "int 30")]
  [TestCase("def f() -> int:\n    m = filter(lambda x: x > 0, range(3))\n    a = len(list(m))\n    return a * 10 + len(list(m))\n", "int 20")]
  [TestCase("def f() -> int:\n    z = zip(range(3), [4, 5, 6])\n    a = len(list(z))\n    return a * 10 + len(list(z))\n", "int 30")]
  [TestCase("def f() -> int:\n    e = enumerate(range(3))\n    a = len(list(e))\n    return a * 10 + len(list(e))\n", "int 30")]
  [TestCase("def f() -> int:\n    g = (x * 2 for x in range(3))\n    a = sum(g)\n    return a * 10 + sum(g)\n", "int 60")]
  [TestCase("def f() -> int:\n    m = map(lambda x: x * 2, range(3))\n    next(m)\n    return sum(m)\n", "int 6")]
  [TestCase(UsedUpOnce, "int 33093")]
  public void AnIteratorOverARange_IsUsedUpOnce(string source, string expected)
    => Assert.That(PythonSnippet.Run(source, "f"), Is.EqualTo(expected));

  /// <summary>The forms outside the subset, each refused by name.</summary>
  [TestCase("    iter(5)\n", "iteration over '5' of the type int is not supported")]
  [TestCase("    next([1])\n", "next of a value of the type list[int], which is no iterator")]
  [TestCase("    it = iter([1])\n    x = next(it, 'a')\n", "next with a default of the type str from an iterator of int")]
  [TestCase("    it = iter([1], 0)\n", "error PLY1802")]
  [TestCase("    next()\n", "error PLY1802")]
  [TestCase("    next(range(3))\n", "next of a value of the type range, which is no iterator")]
  [TestCase("    r = range(3)\n    x = next(r)\n", "next of a value of the type range, which is no iterator")]
  [TestCase("    r = range(3)\n    x = next(r, 7)\n", "next of a value of the type range, which is no iterator")]
  public void FormsOutsideTheSubset_AreRefused(string body, string diagnostic)
    => Assert.That(PythonSnippet.Refusals("def f() -> int:\n" + body + "    return 0\n"), Has.Some.Contains(diagnostic));

  /// <summary>The emitted C# steps the cursor as the interpreter does.</summary>
  [TestCase(Ended)]
  [TestCase(BreakLeaves)]
  [TestCase(Generator)]
  [TestCase(UsedUpOnce)]
  [Category("Slow")]
  public void TheEmittedCSharp_AgreesWithTheInterpreter(string source) {
    var module = PythonSnippet.Module(source);
    var build = GeneratedCSharp.Compile(CSharpEmitter.Emit(module, CSharpProfile.Default).Single().Content, false);
    Assert.That(PythonOutcome.Invoked(build.Method("f"), new PythonCall("f", [])), Is.EqualTo(PythonOutcome.Interpreted(module, new PythonCall("f", []))));
  }

  /// <summary>
  /// A range is iterable but no iterator: next of one CPython refuses with TypeError, also where a
  /// variable, a parameter or a result holds it (#1870).
  /// </summary>
  [TestCase("def g() -> range:\n    return range(2)\n\ndef f() -> int:\n    return next(g())\n")]
  [TestCase("def g(r: range) -> int:\n    return next(r)\n\ndef f() -> int:\n    return g(range(2))\n")]
  [TestCase("def g(r):\n    return next(r)\n\ndef f() -> int:\n    return g(range(2))\n")]
  public void NextOfARange_IsRefusedWherever(string source)
    => Assert.That(PythonSnippet.Refusals(source), Has.Some.Contains("next of a value of the type range, which is no iterator"));

  /// <summary>A name that holds a range or an iterator has no one type, so next of it cannot step a range by accident.</summary>
  [Test]
  public void ARangeOrAnIterator_HasNoType()
    => Assert.That(PythonSnippet.Refusals("def f(c: bool) -> int:\n    r = range(3) if c else map(lambda x: x, [1])\n    return next(r)\n"),
      Has.Some.Contains("error PLY1801: the type of 'r' in 'f' is not known"));

  /// <summary>A range held in a name is iterated anew by every loop and built-in, as a range object is.</summary>
  [Test]
  public void AHeldRange_IsIteratedAnewEachTime()
    => Assert.That(PythonSnippet.Run("def f() -> int:\n    r = range(1, 4)\n    n = 0\n    for x in r:\n        n += x\n    for y in r:\n        n += y * 10\n    return n * 1000 + sum(r) * 10 + len(list(r))\n", "f"), Is.EqualTo("int 66063"));

}
