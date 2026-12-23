using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Precomputed.Support;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// #1883: a generator that yields inside a <c>try</c> with <c>except</c>. Every expected value is what
/// CPython 3.14 gives, on node from ES2020, where a Python int is a BigInt: each source folds what <c>g</c> yields into one int, <c>n * 100 + v + 10</c>,
/// or counts the exception that leaves it.
/// </summary>
[TestFixture]
public sealed class PythonGeneratorTryTests {

  private static readonly (string Name, string Source, string Expected)[] Cases = [
    ("Steps", "def g(xs: list[int]):\n    for x in xs:\n        try:\n            yield 10 // x\n        except ZeroDivisionError:\n            yield -1\n\ndef f() -> int:\n    n = 0\n    for v in g([5, 0, 2]):\n        n = n * 100 + v + 10\n    return n\n", "int 120915"),
    ("Between", "def g(k: int):\n    try:\n        yield 1\n        if k == 0:\n            raise ValueError('x')\n        yield 2\n    except ValueError:\n        yield 3\n    else:\n        yield 4\n    yield 6\n\ndef f() -> int:\n    n = 0\n    for v in g(0):\n        n = n * 100 + v + 10\n    return n\n", "int 111316"),
    ("BetweenElse", "def g(k: int):\n    try:\n        yield 1\n        if k == 0:\n            raise ValueError('x')\n        yield 2\n    except ValueError:\n        yield 3\n    else:\n        yield 4\n    yield 6\n\ndef f() -> int:\n    n = 0\n    for v in g(1):\n        n = n * 100 + v + 10\n    return n\n", "int 11121416"),
    ("WhileCondition", "def g(xs: list[int]):\n    i = 0\n    try:\n        while xs[i] > 0:\n            yield xs[i]\n            i += 1\n    except IndexError:\n        yield 9\n\ndef f() -> int:\n    n = 0\n    for v in g([3, 2]):\n        n = n * 100 + v + 10\n    return n\n", "int 131219"),
    ("WhileEnds", "def g(xs: list[int]):\n    i = 0\n    try:\n        while xs[i] > 0:\n            yield xs[i]\n            i += 1\n    except IndexError:\n        yield 9\n\ndef f() -> int:\n    n = 0\n    for v in g([3, -1]):\n        n = n * 100 + v + 10\n    return n\n", "int 13"),
    ("YieldFrom", "def inner(n: int):\n    yield 1\n    yield 10 // n\n\ndef g(n: int):\n    try:\n        yield from inner(n)\n    except ZeroDivisionError:\n        yield -5\n\ndef f() -> int:\n    n = 0\n    for v in g(0):\n        n = n * 100 + v + 10\n    return n\n", "int 1105"),
    ("YieldFromEnds", "def inner(n: int):\n    yield 1\n    yield 10 // n\n\ndef g(n: int):\n    try:\n        yield from inner(n)\n    except ZeroDivisionError:\n        yield -5\n\ndef f() -> int:\n    n = 0\n    for v in g(2):\n        n = n * 100 + v + 10\n    return n\n", "int 1115"),
    ("LoopStep", "def src(n: int):\n    yield 1\n    yield 10 // n\n    yield 3\n\ndef g(n: int):\n    try:\n        for v in src(n):\n            yield v * 2\n    except ZeroDivisionError:\n        yield 0\n\ndef f() -> int:\n    n = 0\n    for v in g(0):\n        n = n * 100 + v + 10\n    return n\n", "int 1210"),
    ("LoopStepEnds", "def src(n: int):\n    yield 1\n    yield 10 // n\n    yield 3\n\ndef g(n: int):\n    try:\n        for v in src(n):\n            yield v * 2\n    except ZeroDivisionError:\n        yield 0\n\ndef f() -> int:\n    n = 0\n    for v in g(5):\n        n = n * 100 + v + 10\n    return n\n", "int 121416"),
    ("Break", "def g(xs: list[int]):\n    for x in xs:\n        try:\n            if x < 0:\n                break\n            yield x\n        except ValueError:\n            pass\n    yield 50\n\ndef f() -> int:\n    n = 0\n    for v in g([1, -1, 2]):\n        n = n * 100 + v + 10\n    return n\n", "int 1160"),
    ("Continue", "def g(xs: list[int]):\n    for x in xs:\n        try:\n            if x < 0:\n                continue\n            yield x\n        except ValueError:\n            pass\n    yield 50\n\ndef f() -> int:\n    n = 0\n    for v in g([1, -1, 2]):\n        n = n * 100 + v + 10\n    return n\n", "int 111260"),
    ("Return", "def g(k: int):\n    try:\n        yield 1\n        if k == 1:\n            return\n        yield 2\n    except ValueError:\n        yield 3\n    yield 4\n\ndef f() -> int:\n    n = 0\n    for v in g(1):\n        n = n * 100 + v + 10\n    return n\n", "int 11"),
    ("NoReturn", "def g(k: int):\n    try:\n        yield 1\n        if k == 1:\n            return\n        yield 2\n    except ValueError:\n        yield 3\n    yield 4\n\ndef f() -> int:\n    n = 0\n    for v in g(0):\n        n = n * 100 + v + 10\n    return n\n", "int 111214"),
    ("NestedInner", "def g(k: int):\n    try:\n        try:\n            yield 1\n            if k == 1:\n                raise ValueError('v')\n            if k == 2:\n                raise KeyError('k')\n            yield 2\n        except ValueError:\n            yield 3\n        yield 4\n    except KeyError:\n        yield 5\n\ndef f() -> int:\n    n = 0\n    for v in g(1):\n        n = n * 100 + v + 10\n    return n\n", "int 111314"),
    ("NestedOuter", "def g(k: int):\n    try:\n        try:\n            yield 1\n            if k == 1:\n                raise ValueError('v')\n            if k == 2:\n                raise KeyError('k')\n            yield 2\n        except ValueError:\n            yield 3\n        yield 4\n    except KeyError:\n        yield 5\n\ndef f() -> int:\n    n = 0\n    for v in g(2):\n        n = n * 100 + v + 10\n    return n\n", "int 1115"),
    ("NestedNone", "def g(k: int):\n    try:\n        try:\n            yield 1\n            if k == 1:\n                raise ValueError('v')\n            if k == 2:\n                raise KeyError('k')\n            yield 2\n        except ValueError:\n            yield 3\n        yield 4\n    except KeyError:\n        yield 5\n\ndef f() -> int:\n    n = 0\n    for v in g(0):\n        n = n * 100 + v + 10\n    return n\n", "int 111214"),
    ("Tuple", "def g(k: int):\n    try:\n        yield 1\n        if k == 1:\n            raise KeyError('k')\n        yield 10 // k\n    except (KeyError, ZeroDivisionError):\n        yield 7\n\ndef f() -> int:\n    n = 0\n    for v in g(0):\n        n = n * 100 + v + 10\n    return n\n", "int 1117"),
    ("AsName", "def g(k: int):\n    try:\n        yield 1\n        raise ValueError('abc' * k)\n    except ValueError as e:\n        yield len(str(e))\n\ndef f() -> int:\n    n = 0\n    for v in g(4):\n        n = n * 100 + v + 10\n    return n\n", "int 1122"),
    ("Condition", "def g(xs: list[int]):\n    try:\n        if xs[0] > 0:\n            yield 1\n        else:\n            yield 2\n    except IndexError:\n        yield 3\n\ndef f() -> int:\n    n = 0\n    for v in g([]):\n        n = n * 100 + v + 10\n    return n\n", "int 13"),
    ("Handler", "def g(xs: list[int]):\n    try:\n        yield xs[0]\n    except IndexError:\n        yield 2\n        yield 3\n\ndef f() -> int:\n    n = 0\n    for v in g([]):\n        n = n * 100 + v + 10\n    return n\n", "int 1213"),
    ("HandlerNotRun", "def g(xs: list[int]):\n    try:\n        yield xs[0]\n    except IndexError:\n        yield 2\n        yield 3\n\ndef f() -> int:\n    n = 0\n    for v in g([4]):\n        n = n * 100 + v + 10\n    return n\n", "int 14"),
    ("WhileTrue", "def g(xs: list[int]):\n    i = 0\n    try:\n        while True:\n            yield xs[i]\n            i += 1\n    except IndexError:\n        yield 9\n\ndef f() -> int:\n    n = 0\n    for v in g([4, 5]):\n        n = n * 100 + v + 10\n    return n\n", "int 141519"),
    ("ContinueInWhile", "def g(xs: list[int]):\n    i = 0\n    try:\n        while i < len(xs):\n            i += 1\n            if xs[i - 1] < 0:\n                continue\n            yield 10 // xs[i - 1]\n    except ZeroDivisionError:\n        yield -1\n\ndef f() -> int:\n    n = 0\n    for v in g([5, -1, 0, 2]):\n        n = n * 100 + v + 10\n    return n\n", "int 1209"),
    ("OnlyYield", "def g(xs: list[int]):\n    try:\n        yield xs[0]\n    except IndexError:\n        yield 3\n\ndef f() -> int:\n    n = 0\n    for v in g([]):\n        n = n * 100 + v + 10\n    return n\n", "int 13"),
    ("Unmatched", "def g():\n    try:\n        yield 1\n        raise KeyError('k')\n    except ValueError:\n        yield 2\n\ndef f() -> int:\n    n = 0\n    try:\n        for v in g():\n            n += v\n    except (KeyError, ValueError):\n        n += 100\n    return n\n", "int 101"),
    ("RaiseInHandler", "def g():\n    try:\n        yield 1\n        raise ValueError('x')\n    except ValueError:\n        raise KeyError('y')\n\ndef f() -> int:\n    n = 0\n    try:\n        for v in g():\n            n += v\n    except (KeyError, ValueError):\n        n += 100\n    return n\n", "int 101"),
    ("HandlerYieldsThenRaises", "def g():\n    try:\n        yield 1\n        raise KeyError('x')\n    except KeyError:\n        yield 5\n        raise\n\ndef f() -> int:\n    n = 0\n    try:\n        for v in g():\n            n += v\n    except (KeyError, ValueError):\n        n += 100\n    return n\n", "int 106"),
    ("RaiseInNestedHandler", "def g():\n    try:\n        yield 1\n        raise KeyError('a')\n    except KeyError:\n        try:\n            raise ValueError('b')\n        except ValueError:\n            raise\n\ndef f() -> int:\n    n = 0\n    try:\n        for v in g():\n            n += v\n    except (KeyError, ValueError):\n        n += 100\n    return n\n", "int 101"),
    ("BareRaise", "def g():\n    try:\n        yield 1\n        raise KeyError('x')\n    except KeyError:\n        raise\n\ndef f() -> int:\n    n = 0\n    try:\n        for v in g():\n            n += v\n    except (KeyError, ValueError):\n        n += 100\n    return n\n", "int 101"),
    ("Finally", "def g(log: list[int]):\n    try:\n        yield 1\n        raise ValueError('x')\n    except ValueError:\n        log.append(7)\n    finally:\n        log.append(8)\n    yield 2\n\ndef f() -> int:\n    log: list[int] = []\n    n = 0\n    for v in g(log):\n        n = n * 10 + v\n    for x in log:\n        n = n * 10 + x\n    return n\n", "int 1278"),
    ("FinallyInside", "def g(log: list[int]):\n    try:\n        try:\n            yield 1\n            raise ValueError('x')\n        finally:\n            log.append(3)\n    except ValueError:\n        yield 2\n\ndef f() -> int:\n    log: list[int] = []\n    n = 0\n    for v in g(log):\n        n = n * 10 + v\n    for x in log:\n        n = n * 10 + x\n    return n\n", "int 123"),
    ("With", "class M:\n    def __init__(self, log: list[int]) -> None:\n        self.log = log\n\n    def __enter__(self) -> int:\n        self.log.append(1)\n        return 5\n\n    def __exit__(self, exc_type, exc, tb) -> None:\n        self.log.append(2)\n\n\ndef g(log: list[int], k: int):\n    with M(log) as v:\n        yield v\n        yield v // k\n    yield 9\n\ndef f() -> int:\n    log: list[int] = []\n    n = 0\n    try:\n        for v in g(log, 1):\n            n = n * 10 + v\n    except ZeroDivisionError:\n        n = n * 10 + 8\n    for x in log:\n        n = n * 10 + x\n    return n\n", "int 55912"),
    ("WithRaises", "class M:\n    def __init__(self, log: list[int]) -> None:\n        self.log = log\n\n    def __enter__(self) -> int:\n        self.log.append(1)\n        return 5\n\n    def __exit__(self, exc_type, exc, tb) -> None:\n        self.log.append(2)\n\n\ndef g(log: list[int], k: int):\n    with M(log) as v:\n        yield v\n        yield v // k\n    yield 9\n\ndef f() -> int:\n    log: list[int] = []\n    n = 0\n    try:\n        for v in g(log, 0):\n            n = n * 10 + v\n    except ZeroDivisionError:\n        n = n * 10 + 8\n    for x in log:\n        n = n * 10 + x\n    return n\n", "int 5812")
  ];

  private static IEnumerable<TestCaseData> Named(string method)
    => Cases.Select(item => new TestCaseData(item.Source, item.Expected).SetName($"{method}({item.Name})"));

  private static IEnumerable<TestCaseData> Interpreted() => Named(nameof(TheInterpreter_RunsAsCPython));

  private static IEnumerable<TestCaseData> CSharp() => Named(nameof(TheEmittedCSharp_RunsAsCPython));

  private static IEnumerable<TestCaseData> JavaScript() {
    foreach (var level in new[] { "es2020", "es2022" })
      foreach (var item in Cases)
        yield return new TestCaseData(item.Source, item.Expected, level).SetName($"{nameof(TheEmittedJavaScript_OnNode_RunsAsCPython)}({item.Name},{level})");
  }

  [TestCaseSource(nameof(Interpreted))]
  public void TheInterpreter_RunsAsCPython(string source, string expected)
    => Assert.That(PythonSnippet.Run(source, "f"), Is.EqualTo(expected));

  [TestCaseSource(nameof(CSharp)), Category("Slow")]
  public void TheEmittedCSharp_RunsAsCPython(string source, string expected) {
    var build = GeneratedCSharp.Compile(LegalizedCSharp.Emit(PythonSnippet.Module(source), CSharpProfile.Default).Single().Content, false);
    Assert.That(PythonOutcome.Invoked(build.Method("f"), new PythonCall("f", [])), Is.EqualTo(expected));
  }

  [TestCaseSource(nameof(JavaScript)), Category("EndToEnd")]
  public void TheEmittedJavaScript_OnNode_RunsAsCPython(string source, string expected, string level) {
    var profile = JavaScriptProfile.Parse(level, level == "es2022" ? "esm" : "cjs");
    var text = LegalizedJavaScript.Emit(PythonSnippet.Module(source), profile).Single().Content;
    var work = Directory.CreateTempSubdirectory("polypiler-generator-").FullName;
    try {
      File.WriteAllText(Path.Combine(work, "generators" + profile.Extension), text);
      File.WriteAllText(Path.Combine(work, "run.mjs"), $"const ns = await import(\"./generators{profile.Extension}\");\nconst m = ns.default ?? ns;\nconsole.log(String(m.f()));\n");
      var start = new ProcessStartInfo("node", ["run.mjs"]) { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
      using var process = Process.Start(start)!;
      var output = process.StandardOutput.ReadToEnd();
      var error = process.StandardError.ReadToEnd();
      process.WaitForExit();
      Assert.That(process.ExitCode, Is.Zero, error + text);
      Assert.That("int " + output.Trim(), Is.EqualTo(expected), text);
    } finally {
      Directory.Delete(work, true);
    }
  }

  /// <summary>A yield in a finally block, which no target's iterator takes, stays refused by name, with handlers or without.</summary>
  [TestCase("def g():\n    try:\n        yield 1\n    except ValueError:\n        yield 2\n    finally:\n        yield 3\n")]
  [TestCase("def g():\n    try:\n        yield 1\n    finally:\n        yield 3\n")]
  public void AYieldInAFinallyBlock_IsRefused(string source)
    => Assert.That(PythonSnippet.Refusals(source + "\ndef f() -> int:\n    return sum(g())\n"), Has.Some.Contains("(a yield inside a finally block: #760)"));

}
