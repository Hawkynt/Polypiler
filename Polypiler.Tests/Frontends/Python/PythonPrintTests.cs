using System.Collections.Generic;
using System.Numerics;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// <c>print</c> (#1843) beyond the fixture: what a call writes to standard output in an in-memory host,
/// the order CPython evaluates the arguments in, and the calls the import refuses. Each expected text
/// is what CPython 3.14 writes.
/// </summary>
[TestFixture]
public sealed class PythonPrintTests {

  private const string Shown = "def shown(x: int) -> str:\n    print('shown', x)\n    return str(x)\n\n\n";

  private static string Written(string body, long n) {
    var host = new FixedHost([], new Dictionary<string, string>());
    var instance = IrInterpreter.InstantiateHosted(PythonSnippet.Module(Shown + "def f(n: int) -> None:\n" + body), host);
    try {
      instance.Call("f", [new BigInteger(n)]);
    } catch (IrException exception) {
      return host.Output + "raise " + PythonOutcome.Exception(exception.Class.Name);
    }

    return host.Output;
  }

  [TestCase("    print(n, 'a', 1.5, None, True, sep='-', end='!\\n')\n", 3, "3-a-1.5-None-True!\n")]
  [TestCase("    print()\n", 3, "\n")]
  [TestCase("    print(end='')\n    print('x', end='')\n", 3, "x")]
  [TestCase("    print(n, n, sep=None, end=None, file=None, flush=True)\n", 3, "3 3\n")]
  [TestCase("    print(shown(1), shown(2), sep=shown(3), end=shown(4))\n", 0, "shown 1\nshown 2\nshown 3\nshown 4\n1324")]
  [TestCase("    print(shown(1), flush=shown(2) == '2')\n", 0, "shown 1\nshown 2\n1\n")]
  [TestCase("    print('before')\n    print(shown(1), 10 // n, sep=shown(2))\n", 0, "before\nshown 1\nraise ZeroDivisionError")]
  [TestCase("    e = ValueError('bad ' + str(n))\n    print(e, ValueError('x'))\n", 2, "bad 2 x\n")]
  [TestCase("    print(None, 'é💡')\n", 1, "None é💡\n")]
  public void AWrite_IsCPythons(string body, long n, string expected) => Assert.That(Written(body, n), Is.EqualTo(expected));

  [Test]
  public void TheResult_IsNone() => Assert.That(Written("    return print(n)\n", 5), Is.EqualTo("5\n"));

  [TestCase("    print(n, sep=1)\n", "error PLY1802: 'print() with sep of the type int, which raises TypeError,' is not supported")]
  [TestCase("    print(n, end=b'x')\n", "error PLY1802: 'print() with end of the type bytes, which raises TypeError,' is not supported")]
  [TestCase("    print(n, file=n)\n", "error PLY1802: 'print() with file=n' is not supported")]
  [TestCase("    print(n, foo=1)\n", "error PLY1802: 'print() with the keyword argument foo, which raises TypeError,' is not supported")]
  [TestCase("    print(print(n))\n", "error PLY1802: 'the value None of print(n)' is not supported")]
  [TestCase("    print(*[n])\n", "'*args and **kwargs in print(*[n])' is not supported")]
  [TestCase("    print([n])\n", "str() of a value of the type list[int]")]
  public void CallsOutsideTheSubset_AreRefused(string body, string diagnostic)
    => Assert.That(PythonSnippet.Refusals("def f(n: int) -> None:\n" + body), Has.Some.Contains(diagnostic));

}
