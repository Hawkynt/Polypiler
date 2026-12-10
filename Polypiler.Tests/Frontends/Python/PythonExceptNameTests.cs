using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Precomputed.Support;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// #1957: one name bound by several except clauses of different classes: each handler binds a variable of its own, as CPython unbinds the name where the clause ends, so each reads the class it caught. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonExceptNameTests {

  private static readonly (string Name, string Source, long Argument, string Expected)[] Cases = [
  ("RelatedClasses_EachReadAsItsOwn", "class AppError(Exception):\n    pass\n\n\nclass Missing(AppError):\n    pass\n\n\ndef g(n: int) -> str:\n    try:\n        if n > 0:\n            raise Missing('m')\n        raise AppError('a')\n    except Missing as e:\n        return 'M' + str(e)\n    except AppError as e:\n        return 'A' + str(e)\n\n\ndef f(n: int) -> str:\n    return g(n) + g(0)\n", 1L, "String MmAa"),
  ("UnrelatedClasses", "def g(n: int) -> str:\n    d = {1: 2}\n    try:\n        if n > 5:\n            raise ValueError('big')\n        if n not in d:\n            raise KeyError('m' + str(n))\n        return str(d[n])\n    except ValueError as e:\n        return 'V' + str(e)\n    except KeyError as e:\n        return 'K' + str(e)\n\n\ndef f(n: int) -> str:\n    return g(n) + g(1) + g(9)\n", 3L, "String K'm3'2Vbig"),
  ("SystemExitAndException_TheCodeOfItsOwnClass", "def g(n: int) -> str:\n    try:\n        if n > 0:\n            raise SystemExit(n)\n        raise ValueError('v')\n    except SystemExit as e:\n        return 'S' + str(e.code)\n    except Exception as e:\n        return 'E' + str(e)\n\n\ndef f(n: int) -> str:\n    return g(n) + g(0)\n", 4L, "String S4Ev"),
  ("TwoTryStatements", "class AppError(Exception):\n    pass\n\n\nclass Missing(AppError):\n    pass\n\n\ndef f(n: int) -> str:\n    out = ''\n    try:\n        if n > 1:\n            raise Missing('first')\n        out += 'none '\n    except Missing as e:\n        out += 'M:' + str(e) + ' '\n    try:\n        raise ValueError(str(n))\n    except ValueError as e:\n        out += 'V:' + str(e)\n    return out\n", 2L, "String M:first V:2"),
  ("TupleAndBroaderHandlers", "class AppError(Exception):\n    pass\n\n\nclass Missing(AppError):\n    pass\n\n\ndef g(n: int) -> str:\n    try:\n        if n == 1:\n            raise Missing('m')\n        if n == 2:\n            raise KeyError('k' + str(n))\n        raise ZeroDivisionError('z')\n    except (Missing, AppError) as e:\n        return 'A' + str(e)\n    except KeyError as e:\n        return 'K' + str(e)\n    except Exception as e:\n        return 'E' + str(e)\n\n\ndef f(n: int) -> str:\n    return g(n) + g(2) + g(3)\n", 1L, "String AmK'k2'Ez"),
  ("AnEarlierAssignment_HeldAsTheirBase", "class AppError(Exception):\n    pass\n\n\nclass Missing(AppError):\n    pass\n\n\ndef f(n: int) -> str:\n    e = AppError('x')\n    try:\n        raise Missing('m')\n    except Missing as e:\n        return str(e)\n    except ValueError as e:\n        return str(e)\n", 1L, "String m"),
  ("ReadByANestedFunction_HeldAsTheirBase", "class AppError(Exception):\n    pass\n\n\nclass Missing(AppError):\n    pass\n\n\ndef f(n: int) -> str:\n    try:\n        raise Missing('m')\n    except Missing as e:\n        def show() -> str:\n            return str(e)\n        return show()\n    except ValueError as e:\n        return str(e)\n", 1L, "String m"),
  ("ReadByAComprehension_HeldAsTheirBase", "class AppError(Exception):\n    pass\n\n\nclass Missing(AppError):\n    pass\n\n\ndef f(n: int) -> str:\n    try:\n        raise Missing('m')\n    except Missing as e:\n        return ''.join([str(e) for _ in range(n)])\n    except ValueError as e:\n        return str(e)\n", 2L, "String mm"),
  ("InAMethod", "class AppError(Exception):\n    pass\n\n\nclass Missing(AppError):\n    pass\n\n\nclass Finder:\n    def __init__(self, k: int) -> None:\n        self.k = k\n\n    def find(self, n: int) -> str:\n        try:\n            if n > self.k:\n                raise Missing('over')\n            return str(10 // n)\n        except Missing as err:\n            return 'M' + str(err)\n        except ZeroDivisionError as err:\n            return 'Z' + str(err)\n\n\ndef f(n: int) -> str:\n    x = Finder(3)\n    return x.find(n) + x.find(0) + x.find(5)\n", 2L, "String 5Zdivision by zeroMover")
  ];

  private static IEnumerable<TestCaseData> Named(string method)
    => Cases.Select(item => new TestCaseData(item.Source, item.Argument, item.Expected).SetName($"{method}({item.Name})"));

  private static IEnumerable<TestCaseData> Interpreted() => Named(nameof(TheInterpreter_RunsAsCPython));

  private static IEnumerable<TestCaseData> CSharp() => Named(nameof(TheEmittedCSharp_RunsAsCPython));

  private static IEnumerable<TestCaseData> JavaScript() => Named(nameof(TheEmittedJavaScript_OnNode_RunsAsCPython));

  [TestCaseSource(nameof(Interpreted))]
  public void TheInterpreter_RunsAsCPython(string source, long argument, string expected)
    => Assert.That(PythonSnippet.Run(source, "f", argument), Is.EqualTo(expected));

  [TestCaseSource(nameof(CSharp)), Category("Slow")]
  public void TheEmittedCSharp_RunsAsCPython(string source, long argument, string expected) {
    var build = GeneratedCSharp.Compile(LegalizedCSharp.Emit(PythonSnippet.Module(source)).Single().Content, false);
    Assert.That(PythonOutcome.Invoked(build.Method("f"), new PythonCall("f", [argument])), Is.EqualTo(expected));
  }

  [TestCaseSource(nameof(JavaScript)), Category("EndToEnd")]
  public void TheEmittedJavaScript_OnNode_RunsAsCPython(string source, long argument, string expected) {
    var profile = JavaScriptProfile.Parse("es2022", "esm");
    var text = LegalizedJavaScript.Emit(PythonSnippet.Module(source), profile).Single().Content;
    var work = Directory.CreateTempSubdirectory("polypiler-except-name-").FullName;
    try {
      File.WriteAllText(Path.Combine(work, "snippet" + profile.Extension), text);
      File.WriteAllText(Path.Combine(work, "run.mjs"), $"const m = await import(\"./snippet{profile.Extension}\");\nconsole.log(String(m.f({argument}n)));\n");
      var start = new ProcessStartInfo("node", ["run.mjs"]) { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
      using var process = Process.Start(start)!;
      var output = process.StandardOutput.ReadToEnd();
      var error = process.StandardError.ReadToEnd();
      process.WaitForExit();
      Assert.That(process.ExitCode, Is.Zero, error + text);
      var shown = (expected.StartsWith("String ", System.StringComparison.Ordinal) ? "String " : expected.StartsWith("bool ", System.StringComparison.Ordinal) ? "bool " : "int ") + output.TrimEnd('\n', '\r');
      Assert.That(shown, Is.EqualTo(expected), text);
    } finally {
      Directory.Delete(work, true);
    }
  }

  /// <summary>A name read after the handlers, or after a handler inside a handler binds it again, is unbound as CPython has it, also when bound before the try (#2116, #2125), and handlers of classes no type holds both of are refused as before.</summary>
  [TestCase("class AppError(Exception):\n    pass\n\n\nclass Missing(AppError):\n    pass\n\n\ndef f(n: int) -> str:\n    try:\n        raise Missing('m')\n    except Missing as e:\n        pass\n    except ValueError as e:\n        pass\n    return str(e)\n", "'e' may be unbound here")]
  [TestCase("class AppError(Exception):\n    pass\n\n\nclass Missing(AppError):\n    pass\n\n\ndef f(n: int) -> str:\n    try:\n        raise Missing('m')\n    except Missing as e:\n        try:\n            raise ValueError('v')\n        except ValueError as e:\n            pass\n        return str(e)\n    except KeyError as e:\n        return str(e)\n", "'e' may be unbound here")]
  [TestCase("def f(n: int) -> str:\n    e = ValueError('a')\n    try:\n        raise ValueError('m')\n    except ValueError as e:\n        pass\n    return str(e)\n", "'e' may be unbound here")]
  [TestCase("def f(n: int) -> str:\n    try:\n        raise ValueError('m')\n    except ValueError as e:\n        try:\n            raise ValueError('v')\n        except ValueError as e:\n            pass\n        return str(e)\n", "'e' may be unbound here")]
  [TestCase("class AppError(Exception):\n    pass\n\n\nclass Missing(AppError):\n    pass\n\n\ndef f(e: int) -> str:\n    try:\n        raise Missing('m')\n    except Missing as e:\n        return str(e)\n    except ValueError as e:\n        return str(e)\n", "holds values of the types int and Missing")]
  public void BeyondTheSubset_IsRefused(string source, string named)
    => Assert.That(PythonSnippet.Refusals(source), Has.Some.Contains(named).And.None.Contains("PLY0001"));

}
