using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Frontends.Python;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Precomputed.Support;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// #1911: a callback parameter - a parameter the function only calls or passes on - typed by the functions of
/// the module passed in. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonCallbackTests {

  private static readonly (string Name, string Source, long Argument, string Expected)[] Cases = [
  ("ModuleFunction", "def square(x: int) -> int:\n    return x * x\n\ndef apply(g, v: int) -> int:\n    return g(v)\n\ndef f(n: int) -> int:\n    return apply(square, n)\n", 4L, "int 16"),
  ("TwoFunctions", "def inc(x: int) -> int:\n    return x + 1\n\ndef dec(x: int) -> int:\n    return x - 1\n\ndef apply(g, v: int) -> int:\n    return g(v)\n\ndef f(n: int) -> int:\n    return apply(inc, n) * 100 + apply(dec, n)\n", 4L, "int 503"),
  ("UnannotatedTarget", "def square(x):\n    return x * x\n\ndef apply(g, v: int) -> int:\n    return g(v)\n\ndef f(n: int) -> int:\n    return apply(square, n) + 1\n", 5L, "int 26"),
  ("Keyword", "def square(x: int) -> int:\n    return x * x\n\ndef apply(g, v: int) -> int:\n    return g(v)\n\ndef f(n: int) -> int:\n    return apply(v=n, g=square)\n", 6L, "int 36"),
  ("PassedOn", "def square(x: int) -> int:\n    return x * x\n\ndef apply(g, v: int) -> int:\n    return g(v)\n\ndef twice(g, v: int) -> int:\n    return apply(g, apply(g, v))\n\ndef f(n: int) -> int:\n    return twice(square, n)\n", 3L, "int 81"),
  ("NestedFunction", "def apply(g, v: int) -> int:\n    return g(v)\n\ndef f(n: int) -> int:\n    k = 10\n\n    def add(x: int) -> int:\n        return x + k\n\n    return apply(add, n)\n", 4L, "int 14"),
  ("NestedMutates", "def each(g, xs: list[int]) -> None:\n    for x in xs:\n        g(x)\n\ndef f(n: int) -> int:\n    out: list[int] = []\n\n    def keep(x: int) -> None:\n        if x % 2 == 0:\n            out.append(x)\n\n    each(keep, list(range(n)))\n    return sum(out)\n", 7L, "int 12"),
  ("TwoParameters", "def add(x: int, y: int) -> int:\n    return x + y\n\ndef mul(x: int, y: int) -> int:\n    return x * y\n\ndef fold(g, xs: list[int], start: int) -> int:\n    acc = start\n    for x in xs:\n        acc = g(acc, x)\n    return acc\n\ndef f(n: int) -> int:\n    xs = list(range(1, n + 1))\n    return fold(add, xs, 0) * 1000 + fold(mul, xs, 1)\n", 5L, "int 15120"),
  ("Strings", "def shout(s: str) -> str:\n    return s * 2 + '!'\n\ndef apply(g, s: str) -> str:\n    return g(s) + g(s)\n\ndef f(n: int) -> str:\n    return apply(shout, 'ab' * n)\n", 2L, "String abababab!abababab!"),
  ("InLoop", "def square(x: int) -> int:\n    return x * x\n\ndef total(g, n: int) -> int:\n    s = 0\n    for i in range(n):\n        s += g(i)\n    return s\n\ndef f(n: int) -> int:\n    return total(square, n)\n", 5L, "int 30"),
  ("Method", "def square(x: int) -> int:\n    return x * x\n\nclass Box:\n    def __init__(self, v: int) -> None:\n        self.v = v\n\n    def map(self, g) -> int:\n        return g(self.v)\n\ndef f(n: int) -> int:\n    b = Box(n)\n    return b.map(square)\n", 7L, "int 49"),
  ("CallableHint", "from typing import Callable\n\ndef square(x: int) -> int:\n    return x * x\n\ndef apply(g: Callable[[int], int], v: int) -> int:\n    return g(v)\n\ndef f(n: int) -> int:\n    return apply(square, n)\n", 9L, "int 81"),
  ("CallableHintAbc", "from collections.abc import Callable\n\ndef square(x: int) -> int:\n    return x * x\n\ndef apply(g: Callable[[int], int], v: int) -> int:\n    return g(v)\n\ndef f(n: int) -> int:\n    return apply(square, n) - 1\n", 9L, "int 80"),
  ("ResultUsed", "def positive(x: int) -> bool:\n    return x > 0\n\ndef apply(g, v: int) -> bool:\n    return g(v) and g(v + 1)\n\ndef f(n: int) -> int:\n    return (10 if apply(positive, n) else 20) + (1 if apply(positive, -n) else 2)\n", 5L, "int 12"),
  ("Recursive", "def square(x: int) -> int:\n    return x * x\n\ndef walk(g, n: int) -> int:\n    if n == 0:\n        return 0\n    return g(n) + walk(g, n - 1)\n\ndef f(n: int) -> int:\n    return walk(square, n)\n", 4L, "int 30"),
  ("KeywordPassOn", "def square(x: int) -> int:\n    return x * x\n\ndef apply(g, v: int) -> int:\n    return g(v)\n\ndef twice(g, v: int) -> int:\n    return apply(g=g, v=apply(v=v, g=g))\n\ndef f(n: int) -> int:\n    return twice(square, n)\n", 2L, "int 16")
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
    var work = Directory.CreateTempSubdirectory("polypiler-callback-").FullName;
    try {
      File.WriteAllText(Path.Combine(work, "callback" + profile.Extension), text);
      File.WriteAllText(Path.Combine(work, "run.mjs"), $"const m = await import(\"./callback{profile.Extension}\");\nconsole.log(String(m.f({argument}n)));\n");
      var start = new ProcessStartInfo("node", ["run.mjs"]) { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
      using var process = Process.Start(start)!;
      var output = process.StandardOutput.ReadToEnd();
      var error = process.StandardError.ReadToEnd();
      process.WaitForExit();
      Assert.That(process.ExitCode, Is.Zero, error + text);
      var shown = (expected.StartsWith("String ", System.StringComparison.Ordinal) ? "String " : "int ") + output.TrimEnd('\n', '\r');
      Assert.That(shown, Is.EqualTo(expected), text);
    } finally {
      Directory.Delete(work, true);
    }
  }

  /// <summary>A function value that is more than a callback - stored, returned, compared, rebound - and a callback whose functions disagree, refused.</summary>
  [TestCase("def square(x: int) -> int:\n    return x * x\n\ndef pick(g, v: int) -> int:\n    h = g\n    return v\n\ndef f(n: int) -> int:\n    return pick(square, n)\n")]
  [TestCase("def square(x: int) -> int:\n    return x * x\n\ndef keep(g, v: int) -> int:\n    gs = [g]\n    return v\n\ndef f(n: int) -> int:\n    return keep(square, n)\n")]
  [TestCase("def square(x: int) -> int:\n    return x * x\n\ndef same(g, v: int) -> bool:\n    return g == square\n\ndef f(n: int) -> bool:\n    return same(square, n)\n")]
  [TestCase("def square(x: int) -> int:\n    return x * x\n\ndef pick(g):\n    return g\n\ndef f(n: int) -> int:\n    return pick(square)(n)\n")]
  [TestCase("def square(x: int) -> int:\n    return x * x\n\ndef apply(g, v: int) -> int:\n    g = square\n    return g(v)\n\ndef f(n: int) -> int:\n    return apply(square, n)\n")]
  [TestCase("def square(x: int) -> int:\n    return x * x\n\ndef shout(s: str) -> str:\n    return s + '!'\n\ndef apply(g, v):\n    return g(v)\n\ndef f(n: int) -> int:\n    s = apply(shout, 'a')\n    return apply(square, n)\n")]
  [TestCase("def square(x: int) -> int:\n    return x * x\n\ndef add(x: int, y: int) -> int:\n    return x + y\n\ndef apply(g, v: int) -> int:\n    return g(v)\n\ndef f(n: int) -> int:\n    return apply(square, n) + apply(add, n)\n")]
  [TestCase("def apply(g, v: str) -> int:\n    return g(v)\n\ndef f(n: int) -> int:\n    return apply(len, 'ab')\n")]
  [TestCase("def apply(g, v: int) -> int:\n    return g(v)\n\ndef f(n: int) -> int:\n    return apply(lambda x: x + 1, n)\n")]
  [TestCase("def apply(g, v: int) -> int:\n    return g(v)\n\ndef f(n: int) -> int:\n    return apply(n, n)\n")]
  [TestCase("def square(x: int) -> int:\n    return x * x\n\ndef f(n: int) -> int:\n    t = (square, n)\n    return n\n")]
  [TestCase("def gen(x: int):\n    yield x\n\ndef apply(g, v: int) -> int:\n    return sum(g(v))\n\ndef f(n: int) -> int:\n    return apply(gen, n)\n")]
  [TestCase("def square(x: int) -> int:\n    return x * x\n\ndef apply(g, v: int) -> int:\n    return g(v, v)\n\ndef f(n: int) -> int:\n    return apply(square, n)\n")]
  [TestCase("def apply(g, v: int) -> int:\n    def g() -> int:\n        return 1\n\n    return g()\n\ndef square(x: int) -> int:\n    return x * x\n\ndef f(n: int) -> int:\n    return apply(square, n)\n")]
  [TestCase("def square(x: int) -> int:\n    return x * x\n\ndef apply(g, v: int) -> int:\n    try:\n        return g(v)\n    except ValueError as g:\n        return 0\n\ndef f(n: int) -> int:\n    return apply(square, n)\n")]
  [TestCase("def square(x: int) -> int:\n    return x * x\n\ndef apply(g, v: int) -> int:\n    import math as g\n    return v\n\ndef f(n: int) -> int:\n    return apply(square, n)\n")]
  [TestCase("def square(x: int) -> int:\n    return x * x\n\ndef apply(g, v: int) -> int:\n    match v:\n        case g:\n            pass\n    return 0\n\ndef f(n: int) -> int:\n    return apply(square, n)\n")]
  [TestCase("def square(x: int) -> int:\n    return x * x\n\ndef apply(g, v: int) -> int:\n    def h() -> int:\n        return g(v)\n\n    return h()\n\ndef f(n: int) -> int:\n    return apply(square, n)\n")]
  [TestCase("def square(x: int) -> int:\n    return x * x\n\ndef apply(g, v: int) -> int:\n    return g(x=v)\n\ndef f(n: int) -> int:\n    return apply(square, n)\n")]
  [TestCase("class B:\n    def __init__(self) -> None:\n        self.v = 1\n\n    def m(self) -> int:\n        return self()\n")]
  [TestCase("def square(x: int) -> int:\n    return x * x\n\ndef f(n: int) -> int:\n    out: list[int] = []\n    out.append(square)\n    return n\n")]
  [TestCase("def square(x: int) -> int:\n    return x * x\n\ndef apply(g, /, v: int) -> int:\n    return g(v)\n\ndef f(n: int) -> int:\n    return apply(g=square, v=n)\n")]
  [TestCase("from typing import Callable\n\ndef apply(g: Callable[int, int], v: int) -> int:\n    return g(v)\n")]
  [TestCase("from typing import Callable\n\ndef apply(g: Callable[..., int], v: int) -> int:\n    return g(v)\n")]
  [TestCase("from typing import Callable\n\ndef apply(g: Callable[[None], int], v: int) -> int:\n    return g(v)\n")]
  [TestCase("def square(x: int) -> int:\n    return x * x\n\ndef apply(v: int, g=square) -> int:\n    return g(v)\n\ndef f(n: int) -> int:\n    return apply(n)\n")]
  [TestCase("def square(x: int) -> int:\n    return x * x\n\ndef keep(v: int, g=square) -> int:\n    return v\n\ndef f(n: int) -> int:\n    return keep(n)\n")]
  [TestCase("def square(x: int) -> int:\n    return x * x\n\ndef f(n: int) -> int:\n    def inner(v: int, g=square) -> int:\n        return v\n\n    return inner(n)\n")]
  [TestCase("def square(x: int) -> int:\n    return x * x\n\nclass B:\n    def m(self, v: int, g=square) -> int:\n        return v\n\ndef f(n: int) -> int:\n    return B().m(n)\n")]
  [TestCase("def square(x: int) -> int:\n    return x * x\n\nh = square\n\ndef f(n: int) -> int:\n    return n\n")]
  [TestCase("def square(x: int) -> int:\n    return x * x\n\ndef apply(g, v: int) -> int:\n    return g(v)\n\ndef twice(g, v: int) -> int:\n    return [apply][0](g, v)\n\ndef f(n: int) -> int:\n    return twice(square, n)\n")]
  [TestCase("from math import sqrt\n\ndef apply(g, v: float) -> float:\n    return g(v)\n\ndef f(n: int) -> float:\n    return apply(sqrt, 4.0)\n")]
  public void AFunctionValueBeyondACallback_IsRefused(string source)
    => Assert.That(PythonSnippet.Refusals(source), Is.Not.Empty.And.None.Contains("PLY0001"));

  /// <summary>A function of another module of the import passed, and a function of another module that takes the callback. Every expected value is what CPython 3.14 gives.</summary>
  [TestCase("from helper import square\n\ndef apply(g, v: int) -> int:\n    return g(v)\n\ndef f(n: int) -> int:\n    return apply(square, n)\n", "def square(x: int) -> int:\n    return x * x\n", "int 16")]
  [TestCase("import helper\n\ndef cube(x: int) -> int:\n    return x * x * x\n\ndef f(n: int) -> int:\n    return helper.apply(cube, n)\n", "def apply(g, v: int) -> int:\n    return g(v)\n", "int 64")]
  [TestCase("from helper import apply\n\ndef cube(x: int) -> int:\n    return x * x * x\n\ndef f(n: int) -> int:\n    return apply(cube, n) + 1\n", "def apply(g, v: int) -> int:\n    return g(v)\n", "int 65")]
  public void AcrossModules_RunsAsCPython(string source, string helper, string expected) {
    var result = PythonSnippet.Import(source, new PythonImportOptions { Modules = name => name == "helper" ? ("helper.py", helper) : null });
    Assert.That(PythonOutcome.Interpreted(PythonFixture.Module(result), new PythonCall("f", [4L])), Is.EqualTo(expected));
  }

}
