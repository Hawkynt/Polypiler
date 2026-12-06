using System.Linq;
using NUnit.Framework;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// <c>ImportError</c>, <c>ModuleNotFoundError</c> and an import inside a function whose module is
/// outside the import (#1859): the raise CPython makes when the import runs, and the handlers that
/// catch it. Each expected value is CPython 3.14's.
/// </summary>
[TestFixture]
public sealed class PythonImportErrorTests {

  private const string Absent = "    try:\n        import _absent\n        return 1\n    except ImportError:\n        return 2\n";

  private const string AfterStatements = "    x = n * 2\n    try:\n        if n > 0:\n            import _absent\n            x = 100\n        return str(x)\n    except ModuleNotFoundError as e:\n        return str(e) + ' ' + str(x)\n";

  private const string Raised = "    try:\n        raise ImportError('x' + str(n))\n    except (KeyError, ImportError) as e:\n        return str(isinstance(e, ImportError)) + str(isinstance(e, ModuleNotFoundError)) + str(e)\n";

  private const string Outer = "    try:\n        try:\n            import _absent.sub\n        except ValueError:\n            return 'value'\n        return 'none'\n    except ImportError as e:\n        return 'outer ' + str(e)\n";

  private const string FromImport = "    try:\n        from _absent import thing\n        return 'imported'\n    except ImportError as e:\n        return str(e)\n";

  [TestCase("int", Absent, 0L, "int 2")]
  [TestCase("str", AfterStatements, 0L, "String 0")]
  [TestCase("str", AfterStatements, 3L, "String No module named '_absent' 6")]
  [TestCase("str", Raised, 3L, "String TrueFalsex3")]
  [TestCase("str", Outer, 0L, "String outer No module named '_absent'")]
  [TestCase("str", FromImport, 0L, "String No module named '_absent'")]
  public void TheResult_IsCPythons(string result, string body, long n, string expected)
    => Assert.That(PythonSnippet.Run($"def f(n: int) -> {result}:\n" + body, "f", n), Is.EqualTo(expected));

  [Test]
  public void AFailingImportWithoutAHandler_Raises()
    => Assert.That(PythonSnippet.Run("def f(n: int) -> int:\n    import _absent\n    return n\n", "f", 1L), Does.Contain("raise"));

  [Test]
  public void AFailingImportInAMethodAMatchAndAnElse_RaisesThereAndIsACaveat() {
    var source = "class C:\n    'C.'\n\n    def m(self, n: int) -> str:\n        match n:\n            case 1:\n                import _absent\n                return 'one'\n            case _:\n                pass\n        try:\n            pass\n        except ValueError:\n            pass\n        else:\n            import _absent\n        finally:\n            pass\n        return 'other'\n\n\n"
      + "def f(n: int) -> str:\n    try:\n        return C().m(n)\n    except ImportError as e:\n        return str(e)\n";
    Assert.That(PythonSnippet.Run(source, "f", 1L), Is.EqualTo("String No module named '_absent'"));
    var imported = PythonSnippet.Import(source);
    Assert.That(imported.Caveats.Select(caveat => caveat.Description), Has.Some.Contains("(here: _absent)"));
  }

  [Test]
  public void AnImportInsideAFunctionThatSucceeds_IsStillRefused()
    => Assert.That(PythonSnippet.Refusals("def f(n: int) -> int:\n    import math\n    return n\n"), Has.Some.Contains("error PLY1833: 'import math' is neither part of this import nor in the Python call map: an import inside a function"));

}
