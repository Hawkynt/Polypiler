using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Python;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// A module-level <c>try</c> that imports (#1753), case by case: which of its statements run, the
/// handler that catches, the caveat, and every shape the import refuses. The module <c>local</c> (and
/// <c>pkg.sub</c>, the same source) is part of the import; a module named <c>_missing</c> or alike is
/// not, for the translation or for CPython.
/// </summary>
[TestFixture]
public sealed class PythonModuleTryTests {

  private const string Local = "def g(n: int) -> int:\n    return n * 5\n\n\nK = 7\n";

  private static PythonImportOptions Options(string main, string? loop) => new() {
    Modules = name => name switch {
      "local" or "pkg.sub" => (name + ".py", Local),
      // A package that tries its accelerator first, relative to itself.
      "pkg" => ("pkg/__init__.py", "try:\n    from ._fast import K\nexcept ImportError:\n    K = 9\n"),
      "loop" when loop is not null => ("loop.py", loop),
      "snippet" when loop is not null => ("snippet.py", main),
      _ => null
    }
  };

  private static PythonImportResult Import(string source, string? loop = null) => PythonSnippet.Import(source, Options(source, loop));

  private static string Run(string source)
    => PythonOutcome.Interpreted(PythonFixture.Module(Import(source)), new PythonCall("f", [2L]), PythonOutcome.ShowPython);

  private static bool Falls(string source) => Import(source).Caveats.Any(caveat => caveat.Id == PythonFrontend.ImportFallback);

  [TestCase("def f(n: int) -> int:\n    return n + 1\n\n\ntry:\n    from _no_such_accelerator import f\nexcept ImportError:\n    pass\n", "int 3", true)]
  [TestCase("try:\n    from local import g\nexcept ImportError:\n    def g(n: int) -> int:\n        return -n\n\n\ndef f(n: int) -> int:\n    return g(n)\n", "int 10", false)]
  [TestCase("try:\n    import _missing\nexcept ModuleNotFoundError:\n    X = 1\nexcept ImportError:\n    X = 2\n\n\ndef f(n: int) -> int:\n    return X\n", "int 1", true)]
  [TestCase("try:\n    from local import absent\nexcept ModuleNotFoundError:\n    X = 1\nexcept ImportError:\n    X = 2\n\n\ndef f(n: int) -> int:\n    return X\n", "int 2", false)]
  [TestCase("try:\n    import _missing\nexcept (AttributeError, ModuleNotFoundError):\n    X = 1\n\n\ndef f(n: int) -> int:\n    return X\n", "int 1", true)]
  [TestCase("try:\n    import math\nexcept ImportError:\n    X = -1.0\nelse:\n    X = math.sqrt(4.0)\n\n\ndef f(n: int) -> float:\n    return X\n", "float 2.0", false)]
  [TestCase("X = 1\ntry:\n    X = 2\n    import _missing\n    X = 3\nexcept ImportError:\n    X = X * 10\n\n\ndef f(n: int) -> int:\n    return X\n", "int 20", true)]
  [TestCase("try:\n    from _missing import *\nexcept ImportError:\n    X = 4\n\n\ndef f(n: int) -> int:\n    return X\n", "int 4", true)]
  [TestCase("try:\n    import _missing\n    print('never')\nexcept ImportError:\n    X = 5\n\n\ndef f(n: int) -> int:\n    return X\n", "int 5", true)]
  [TestCase("try:\n    from _a import h\nexcept ImportError:\n    try:\n        from local import g as h\n    except ImportError:\n        pass\n\n\ndef f(n: int) -> int:\n    return h(n)\n", "int 10", true)]
  [TestCase("try:\n    from pkg import sub\nexcept ImportError:\n    pass\n\n\ndef f(n: int) -> int:\n    return sub.K + n\n", "int 9", false)]
  [TestCase("from pkg import K\n\n\ndef f(n: int) -> int:\n    return K + n\n", "int 11", true)]
  [TestCase("try:\n    from local import K\nexcept ImportError:\n    K = 0\nelse:\n    pass\n\n\ndef f(n: int) -> int:\n    return K\n", "int 7", false)]
  public void ATry_RunsTheStatementsCPythonRuns(string source, string expected, bool fallback) {
    Assert.That(Run(source), Is.EqualTo(expected));
    Assert.That(Falls(source), Is.EqualTo(fallback));
  }

  /// <summary>The caveat names the modules outside the import whose handlers ran, each once.</summary>
  [Test]
  public void TheCaveat_NamesTheModulesOutsideTheImport()
    => Assert.That(Import("try:\n    import _a\nexcept ImportError:\n    pass\ntry:\n    from _b import x\nexcept ImportError:\n    pass\ntry:\n    import _a\nexcept ImportError:\n    pass\n\n\ndef f(n: int) -> int:\n    return n\n")
      .Caveats.Single().Description, Does.EndWith("(here: _a, _b)"));

  [TestCase("try:\n    X = 1\nexcept AttributeError:\n    X = 2\n", "snippet.py(1,1): error PLY1810: statement 'module-level try with except AttributeError' is not supported by the Python frontend")]
  [TestCase("try:\n    import _missing\nexcept ImportError:\n    pass\nfinally:\n    pass\n", "error PLY1810: statement 'module-level try with finally' is not supported")]
  [TestCase("try:\n    import _missing\nexcept:\n    pass\n", "error PLY1810: statement 'module-level try with a bare except' is not supported")]
  [TestCase("try:\n    import _missing\nexcept ImportError as e:\n    pass\n", "error PLY1810: statement 'module-level try with except ImportError as e' is not supported")]
  [TestCase("try:\n    import _missing\nexcept (ValueError, KeyError):\n    pass\n", "error PLY1810: statement 'module-level try with except (ValueError, KeyError)' is not supported")]
  [TestCase("try:\n    import _missing\nexcept ImportError.x:\n    pass\n", "error PLY1810: statement 'module-level try with except ImportError.x' is not supported")]
  [TestCase("try:\n    from local import absent\nexcept ModuleNotFoundError:\n    pass\n", "'local.absent' is neither part of this import nor in the Python call map: 'local' has no function or class 'absent'")]
  [TestCase("try:\n    from local import *\nexcept ImportError:\n    pass\n", "is neither part of this import nor in the Python call map: a star import")]
  [TestCase("try:\n    from math import no_such_function\nexcept ImportError:\n    pass\n", "'math.no_such_function' is neither part of this import nor in the Python call map")]
  [TestCase("try:\n    from . import sibling\nexcept ImportError:\n    pass\n", "'sibling' is neither part of this import nor in the Python call map")]
  public void AShapeOutsideTheScope_IsRefused(string source, string diagnostic)
    => Assert.That(Import(source).Diagnostics.Select(found => found.ToString()), Has.Some.Contains(diagnostic));

  /// <summary>A module of the import that tries to import the module importing it meets the cycle, as an import outside a try does.</summary>
  [Test]
  public void ACycleInATry_IsRefusedAsACycle()
    => Assert.That(Import("import loop\n\n\ndef f(n: int) -> int:\n    return n\n", "try:\n    from snippet import f\nexcept ImportError:\n    pass\n").Diagnostics.Select(found => found.ToString()),
      Has.Some.Contains("the modules import each other in a cycle"));

}
