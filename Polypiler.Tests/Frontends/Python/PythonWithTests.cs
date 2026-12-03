using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// The <c>with</c> statement (#1758), case by case: what <c>__exit__</c> is given and what its result
/// does, the names the expansion brings, and every shape the import refuses with the construct it
/// names. Every value is the one CPython 3.14 gives; the fixture <c>tests/fixtures/python/with</c>
/// holds the rest.
/// </summary>
[TestFixture]
public sealed class PythonWithTests {

  // A manager whose __exit__ logs the exception it is given and returns a result of its own.
  private const string Quiet = "class Quiet:\n    def __init__(self, log: list[str], result: RESULT) -> None:\n        self.log = log\n        self.result = result\n\n"
    + "    def __enter__(self) -> \"Quiet\":\n        return self\n\n"
    + "    def __exit__(self, exc_type, exc, tb) -> RESULT:\n        self.log.append(str(exc))\n        return self.result\n\n\n"
    + "def f(n: int) -> int:\n    log: list[str] = []\n    try:\n        with Quiet(log, VALUE):\n            if n > 0:\n                raise ValueError(\"boom\")\n            log.append(\"body\")\n"
    + "    except ValueError:\n        log.append(\"passed on\")\n    return len(log) * 10 + n\n";

  private const string Tracked = "class Tracked:\n    def __init__(self, log: list[str]) -> None:\n        self.log = log\n        self.name = \"t\"\n\n"
    + "    def __enter__(self) -> \"Tracked\":\n        return self\n\n"
    + "    def __exit__(self, exc_type, exc, tb) -> bool:\n        self.log.append(\"exit \" + str(exc is None) + \" \" + str(tb is None) + \" \" + str(exc_type is not None))\n        return False\n\n\n";

  private const string Returns = Tracked + "def g(log: list[str]) -> str:\n    with Tracked(log) as t:\n        return t.name\n\n\n"
    + "def f(n: int) -> str:\n    log: list[str] = []\n    return g(log) + \"|\" + \"|\".join(log)\n";

  private const string Raises = Tracked + "def f(n: int) -> str:\n    log: list[str] = []\n    try:\n        with Tracked(log):\n            raise KeyError(\"k\")\n"
    + "    except KeyError as e:\n        log.append(str(e))\n    return \"|\".join(log)\n";

  // The function already has the names the expansion would take first.
  private const string Named = Tracked + "def f(n: int) -> str:\n    log: list[str] = []\n    manager = Tracked(log)\n    exited = n\n    with manager as t:\n        log.append(t.name + str(exited))\n"
    + "    return \"|\".join(log)\n";

  // A with in a nested function and in a case of a match: the expansion reaches every block of a function.
  private const string Nested = Tracked + "def f(n: int) -> str:\n    log: list[str] = []\n\n    def inner() -> None:\n        with Tracked(log):\n            log.append(\"in\")\n\n"
    + "    inner()\n    match n:\n        case 1:\n            with Tracked(log):\n                log.append(\"one\")\n        case _:\n            pass\n    return \"|\".join(log)\n";

  private const string HandlerEnd = "def g(n: int) -> str:\n    try:\n        if n > 0:\n            raise ValueError(\"v\")\n        return \"a\"\n    except ValueError:\n        pass\n\n\n"
    + "def f(n: int) -> str:\n    return str(g(n))\n";

  private const string KeyErrorText = "def f(n: int) -> str:\n    try:\n        raise KeyError(\"k\" + str(n))\n    except KeyError as e:\n        return str(e)\n";

  // A function whose end a suppressed exception reaches returns its value or None: a variant, shown as the value it holds.
  private static string Show(object? value) => PythonOutcome.ShowPython(value is IrVariant variant ? variant.Value : value);

  private static string QuietWith(string type, string value) => Quiet.Replace("RESULT", type, System.StringComparison.Ordinal).Replace("VALUE", value, System.StringComparison.Ordinal);

  private static readonly object[] _cases = [
    // A true result suppresses the exception: the statement after the with runs; a false one passes it on.
    new object[] { QuietWith("bool", "True"), 0L, "int 20" },
    new object[] { QuietWith("bool", "True"), 1L, "int 11" },
    new object[] { QuietWith("bool", "False"), 0L, "int 20" },
    new object[] { QuietWith("bool", "False"), 1L, "int 21" },
    new object[] { QuietWith("int", "2"), 1L, "int 11" },
    new object[] { QuietWith("int", "0"), 1L, "int 21" },
    new object[] { Returns, 0L, "str 't|exit True True False'" },
    new object[] { Raises, 0L, "str \"exit False False True|'k'\"" },
    new object[] { Named, 1L, "str 't1|exit True True False'" },
    new object[] { KeyErrorText, 1L, "str \"'k1'\"" },
    // The end of a function a handler reaches returns None, its result a variant.
    new object[] { HandlerEnd, 0L, "str 'a'" },
    new object[] { HandlerEnd, 1L, "str 'None'" },
    new object[] { Nested, 0L, "str 'in|exit True True False'" },
    new object[] { Nested, 1L, "str 'in|exit True True False|one|exit True True False'" }
  ];

  [TestCaseSource(nameof(_cases))]
  public void TheImport_DoesWhatCPythonDid(string source, long n, string expected)
    => Assert.That(PythonOutcome.Interpreted(PythonSnippet.Module(source), new PythonCall("f", [n]), Show), Is.EqualTo(expected));

  [TestCaseSource(nameof(_cases)), Category("Slow")]
  public void TheEmittedCSharp_DoesWhatCPythonDid(string source, long n, string expected) {
    var build = GeneratedCSharp.Compile(LegalizedCSharp.Emit(PythonSnippet.Module(source)).Single().Content, false);
    Assert.That(PythonOutcome.Invoked(build.Method("f"), new PythonCall("f", [n]), Show), Is.EqualTo(expected));
  }

  [Test]
  public void TheExpansion_CallsExitOnce_FromTheHandlerOrTheFinally() {
    var function = PythonSnippet.Module(Returns).Functions.Single(function => function.Name == "g");
    var statements = function.Body.Statements.SelectMany(PythonSnippet.Statements).ToList();
    Assert.That(statements.OfType<IrTry>().Count(attempt => attempt.Finally is not null), Is.EqualTo(1));
    Assert.That(statements.OfType<IrTry>().Count(attempt => attempt.Catches.Count == 1), Is.EqualTo(1));
  }

  [TestCase(Tracked + "def f(p: str) -> str:\n    with open(p) as h:\n        return h.read()\n", "snippet.py(15,10): error PLY1843: exception construct 'with open(p)' is not supported by the Python frontend")]
  [TestCase(Tracked + "def f(n: int) -> int:\n    log: list[str] = []\n    with Tracked(log) as (a, b):\n        pass\n    return n\n", "snippet.py(16,10): error PLY1843: exception construct 'with Tracked(log) as (a, b)' is not supported by the Python frontend")]
  [TestCase("def f(n: int) -> int:\n    with n:\n        pass\n    return n\n", "snippet.py(2,10): error PLY1843: exception construct 'with n' is not supported by the Python frontend")]
  [TestCase(Tracked + "with Tracked([]):\n    pass\n\n\ndef f(n: int) -> int:\n    return n\n", "snippet.py(14,1): error PLY1810: statement 'module-level with Tracked([]):…' is not supported by the Python frontend")]
  [TestCase("class M:\n    def __enter__(self) -> int:\n        return 1\n\n\ndef f(n: int) -> int:\n    with M() as v:\n        return v\n", "snippet.py(7,10): error PLY1843: exception construct 'with M()' is not supported by the Python frontend")]
  [TestCase("def f(n: int) -> int:\n    with n.real:\n        pass\n    return n\n", "snippet.py(2,10): error PLY1843: exception construct 'with n.real' is not supported by the Python frontend")]
  [TestCase(Tracked + "def f(n: int) -> int:\n    with Tracked.make([]):\n        pass\n    return n\n", "snippet.py(15,10): error PLY1843: exception construct 'with Tracked.make([])' is not supported by the Python frontend")]
  public void Shapes_OutsideTheSubset_AreRefused(string source, string expected)
    => Assert.That(string.Join("\n", PythonSnippet.Refusals(source)), Is.EqualTo(expected));

  [TestCase("class M:\n    def __enter__(self) -> int:\n        return 1\n\n    def __exit__(self, *args) -> None:\n        self.n = len(args)\n\n\ndef f(n: int) -> int:\n    with M() as v:\n        return v\n", "'*args of __exit__'")]
  [TestCase("class M:\n    def __enter__(self) -> int:\n        return 1\n\n    def __exit__(self, exc_type, exc, tb) -> bool:\n        return exc_type.__name__ == \"ValueError\"\n\n\ndef f(n: int) -> int:\n    with M() as v:\n        return v\n", "__name__")]
  [TestCase("class M:\n    def __enter__(self) -> int:\n        return 1\n\n    def __exit__(self, *args) -> None:\n        pass\n\n\ndef f(n: int):\n    with M() as v:\n        yield v\n", "a yield inside a try with except")]
  [TestCase(Tracked + "def f(n: int) -> int:\n    class Inner:\n        pass\n\n    with Tracked([]):\n        pass\n    return n\n", "nested class")]
  public void Uses_OutsideTheSubset_AreRefused(string source, string named)
    => Assert.That(string.Join("\n", PythonSnippet.Refusals(source)), Does.Contain(named));

}
