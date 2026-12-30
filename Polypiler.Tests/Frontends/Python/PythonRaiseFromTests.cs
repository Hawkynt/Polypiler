using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// <c>raise E from C</c> (#1828): the exception is made, then the cause, then the exception raised;
/// the cause is <c>None</c>, a class of exception, an exception or an optional one, and anything else
/// is refused, as CPython raises <c>TypeError</c> for it. Every value is the one CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonRaiseFromTests {

  private const string Causes = "from typing import Optional\n\nclass Mine(ValueError):\n    pass\n\n"
    + "def made(log: list[str], text: str) -> ValueError:\n    log.append(text)\n    return ValueError(text)\n\n"
    + "def cause(log: list[str]) -> KeyError:\n    log.append('cause')\n    return KeyError('c')\n\n"
    + "def boom(log: list[str]) -> KeyError:\n    log.append('boom')\n    raise IndexError('boom')\n\n"
    + "def nothing(log: list[str]) -> None:\n    log.append('nothing')\n\n"
    + "def none_or(n: int) -> Optional[KeyError]:\n    return None if n == 0 else KeyError('k')\n\n"
    + "def f(n: int) -> str:\n    log: list[str] = []\n    try:\n        try:\n            log.append(str(10 // n))\n"
    + "            if n == 1:\n                raise made(log, 'exc') from cause(log)\n"
    + "            if n == 2:\n                raise ValueError('cls') from KeyError\n"
    + "            if n == 3:\n                raise Mine('mine') from KeyError('k')\n"
    + "            if n == 4:\n                raise made(log, 'first') from boom(log)\n"
    + "            if n == 5:\n                raise ValueError('opt') from none_or(n - 5)\n"
    + "            if n == 6:\n                raise ValueError('opt') from none_or(n)\n"
    + "            if n == 7:\n                raise ValueError from None\n"
    + "            if n == 8:\n                d: dict[int, int] = {}\n                return str(d[n])\n"
    + "            if n == 9:\n                raise ValueError('n') from nothing(log)\n"
    + "            return 'none'\n"
    + "        except ZeroDivisionError as err:\n            raise ValueError('zero') from err\n"
    + "        except KeyError:\n            raise ValueError('key') from None\n"
    + "    except ValueError as e:\n        return ','.join(log) + ':' + str(e) + ':' + str(isinstance(e, Mine))\n"
    + "    except IndexError as i:\n        return ','.join(log) + ':index ' + str(i)\n";

  private static readonly object[] _cases = [
    // from an exception a handler caught, and from None in a handler.
    new object[] { 0L, "str ':zero:False'" },
    new object[] { 8L, "str '1:key:False'" },
    // The exception is made first, then the cause.
    new object[] { 1L, "str '10,exc,cause:exc:False'" },
    new object[] { 2L, "str '5:cls:False'" },
    new object[] { 3L, "str '3:mine:True'" },
    // A cause that raises: its exception goes on, the one made first is not raised.
    new object[] { 4L, "str '2,first,boom:index boom'" },
    // An optional cause, None or not.
    new object[] { 5L, "str '2:opt:False'" },
    new object[] { 6L, "str '1:opt:False'" },
    new object[] { 7L, "str '1::False'" },
    // A cause that is None made by a call: the call is made.
    new object[] { 9L, "str '1,nothing:n:False'" },
    new object[] { 10L, "str 'none'" }
  ];

  [TestCaseSource(nameof(_cases))]
  public void TheImport_DoesWhatCPythonDid(long n, string expected)
    => Assert.That(PythonOutcome.Interpreted(PythonSnippet.Module(Causes), new PythonCall("f", [n]), PythonOutcome.ShowPython), Is.EqualTo(expected));

  [TestCaseSource(nameof(_cases)), Category("Slow")]
  public void TheEmittedCSharp_DoesWhatCPythonDid(long n, string expected) {
    var build = GeneratedCSharp.Compile(LegalizedCSharp.Emit(PythonSnippet.Module(Causes)).Single().Content, false);
    Assert.That(PythonOutcome.Invoked(build.Method("f"), new PythonCall("f", [n]), PythonOutcome.ShowPython), Is.EqualTo(expected));
  }

  // CPython raises TypeError: exception causes must derive from BaseException.
  [TestCase("n", "snippet.py(5,32): error PLY1843: exception construct 'raise … from a value of the type int, which raises TypeError,' is not supported by the Python frontend")]
  [TestCase("'x'", "snippet.py(5,32): error PLY1843: exception construct 'raise … from a value of the type str, which raises TypeError,' is not supported by the Python frontend")]
  [TestCase("C", "snippet.py(5,32): error PLY1843: exception construct 'raise … from C, which is no exception' is not supported by the Python frontend")]
  [TestCase("C()", "snippet.py(5,32): error PLY1843: exception construct 'raise … from C(), which is no exception' is not supported by the Python frontend")]
  [TestCase("KeyError('a', 'b')", "snippet.py(5,32): error PLY1843: exception construct 'an exception made with other arguments than a message: KeyError('a', 'b')' is not supported by the Python frontend")]
  public void ACauseThatIsNoException_IsRefused(string cause, string expected)
    => Assert.That(string.Join("\n", PythonSnippet.Refusals($"class C:\n    pass\n\ndef f(n: int) -> int:\n    raise ValueError('v') from {cause}\n")), Is.EqualTo(expected));
}
