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
/// #1920: a lambda, a built-in or a bound method passed where a function is taken - to a callback parameter,
/// as <c>key=</c>, to <c>map</c> and <c>filter</c>. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonCallbackValueTests {

  private static readonly (string Name, string Source, long Argument, string Expected)[] Cases = [
  ("LambdaToCallback", "def apply(g, v: int) -> int:\n    return g(v)\n\ndef f(n: int) -> int:\n    k = 3\n    return apply(lambda x: x * k, n)\n", 4L, "int 12"),
  ("LambdaTwoParameters", "def fold(g, xs: list[int], start: int) -> int:\n    acc = start\n    for x in xs:\n        acc = g(acc, x)\n    return acc\n\ndef f(n: int) -> int:\n    return fold(lambda a, b: a * 10 + b, list(range(1, n + 1)), 0)\n", 4L, "int 1234"),
  ("LambdaAndFunction", "def square(x: int) -> int:\n    return x * x\n\ndef apply(g, v: int) -> int:\n    return g(v)\n\ndef f(n: int) -> int:\n    return apply(square, n) * 100 + apply(lambda x: x + 1, n)\n", 5L, "int 2506"),
  ("LambdaStr", "def twice(g, s: str) -> str:\n    return g(g(s))\n\ndef f(n: int) -> str:\n    return twice(lambda s: s + '!', 'ab' * n)\n", 2L, "String abab!!"),
  ("KeyLen", "def f(n: int) -> int:\n    words = ['ccc', 'a', 'bb']\n    return len(sorted(words, key=len)[n])\n", 2L, "int 3"),
  ("MaxKeyLen", "def f(n: int) -> str:\n    words = ['bb', 'a' * n, 'ccc']\n    return max(words, key=len)\n", 5L, "String aaaaa"),
  ("MinKeyAbs", "def f(n: int) -> int:\n    return min(range(-n, n), key=abs) + 10\n", 3L, "int 10"),
  ("SortKeyLen", "def f(n: int) -> str:\n    words = ['ccc', 'a', 'bb', 'd' * n]\n    words.sort(key=len)\n    return ','.join(words)\n", 4L, "String a,bb,ccc,dddd"),
  ("MapStr", "def f(n: int) -> str:\n    return ','.join(list(map(str, range(n))))\n", 4L, "String 0,1,2,3"),
  ("FilterBool", "def f(n: int) -> int:\n    return len(list(filter(bool, [0, 1, 2, 0, n])))\n", 3L, "int 3"),
  ("BuiltinToCallback", "def apply(g, v: int) -> int:\n    return g(v)\n\ndef f(n: int) -> int:\n    return apply(abs, -n)\n", 6L, "int 6"),
  ("BuiltinTwoArguments", "def combine(g, a: int, b: int) -> int:\n    return g(a, b)\n\ndef f(n: int) -> int:\n    return combine(max, n, 7) + combine(min, n, 7)\n", 3L, "int 10"),
  ("BoundMethodKey", "def f(n: int) -> int:\n    order = [3, 1, 2]\n    ys = sorted([1, 2, 3], key=order.index)\n    return ys[0] * 100 + ys[1] * 10 + ys[2] + n\n", 0L, "int 312"),
  ("BoundMethodMap", "def f(n: int) -> int:\n    xs = [1, 2, 2, 3, 3, 3]\n    counts = list(map(xs.count, [1, 2, 3]))\n    return sum(counts) * 10 + counts[n]\n", 2L, "int 63"),
  ("BoundMethodCallback", "def each(g, xs: list[int]) -> None:\n    for x in xs:\n        g(x)\n\ndef f(n: int) -> int:\n    out: list[int] = []\n    each(out.append, list(range(n)))\n    return sum(out)\n", 5L, "int 10"),
  ("BoundMethodParameter", "def each(g, xs: list[int]) -> None:\n    for x in xs:\n        g(x * 2)\n\ndef fill(out: list[int], n: int) -> None:\n    each(out.append, list(range(n)))\n\ndef f(n: int) -> int:\n    ys: list[int] = []\n    fill(ys, n)\n    return sum(ys)\n", 4L, "int 12"),
  ("KeywordCallback", "OFFSET = 1\n\ndef square(x: int) -> int:\n    return x * x\n\ndef apply(g, v: int) -> int:\n    return g(v)\n\ndef f(n: int) -> int:\n    return apply(g=abs, v=-n) + square(OFFSET)\n", 6L, "int 7"),
  ("NestedCallback", "def f(n: int) -> int:\n    def twice(g, v: int) -> int:\n        return g(g(v))\n\n    return twice(abs, -n) + twice(lambda x: x + 1, n)\n", 3L, "int 8"),
  ("OtherBindings", "import math\n\ndef f(n: int) -> int:\n    xs = [n, -9]\n    match n:\n        case m if m > 0:\n            total = m + 1\n        case _:\n            total = 0\n    try:\n        total += math.gcd(4, 6)\n    except ValueError as error:\n        total = 0\n    return max(xs, key=abs) + total\n", 5L, "int -1")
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
    var work = Directory.CreateTempSubdirectory("polypiler-callback-value-").FullName;
    try {
      File.WriteAllText(Path.Combine(work, "alias" + profile.Extension), text);
      File.WriteAllText(Path.Combine(work, "run.mjs"), $"const m = await import(\"./alias{profile.Extension}\");\nconsole.log(String(m.f({argument}n)));\n");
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

  /// <summary>A lambda with a default, a shadowed built-in, a bound method on a receiver that can change, and a function value passed where no callback is taken stay refused.</summary>
  [TestCase("def apply(g, v: int) -> int:\n    return g(v)\n\ndef f(n: int) -> int:\n    return apply(lambda x, y=1: x + y, n)\n")]
  [TestCase("def f(n: int) -> int:\n    len = 3\n    return sorted([n], key=len)[0]\n")]
  [TestCase("def f(n: int) -> int:\n    order = [3, 1, 2]\n    ys = sorted([1, 2, 3], key=order.index)\n    order = [1]\n    return ys[0]\n")]
  [TestCase("class Box:\n    def __init__(self) -> None:\n        self.items: list[int] = []\n\n    def fill(self, n: int) -> int:\n        return len(list(map(self.items.count, [n])))\n")]
  [TestCase("def keep(g, v: int) -> int:\n    h = g\n    return v\n\ndef f(n: int) -> int:\n    return keep(lambda x: x, n)\n")]
  [TestCase("def keep(g, v: int) -> int:\n    h = g\n    return v\n\ndef f(n: int) -> int:\n    return keep(abs, n)\n")]
  [TestCase("def apply(g, v: int) -> int:\n    return g(v) + g(v, v)\n\ndef f(n: int) -> int:\n    return apply(max, n)\n")]
  [TestCase("def apply(g, v: int) -> int:\n    return g(*[v])\n\ndef f(n: int) -> int:\n    return apply(abs, n)\n")]
  [TestCase("def f(n: int) -> int:\n    order = [3, 1, 2]\n\n    def reset() -> None:\n        nonlocal order\n        order = [1, 2, 3]\n\n    reset()\n    return sorted([1, 2, 3], key=order.index)[0]\n")]
  [TestCase("order = [3, 1, 2]\n\ndef f(n: int) -> int:\n    global order\n    return sorted([1, 2, 3], key=order.index)[0]\n")]
  [TestCase("def apply(g, v: int) -> int:\n    return g(v)\n\ndef f(n: int) -> int:\n    apply = max\n    return apply(abs, n)\n")]
  [TestCase("def keep(g, v: int) -> int:\n    return v\n\ndef f(n: int) -> int:\n    return keep(lambda x: x, n)\n")]
  [TestCase("def apply(g, v: int) -> int:\n    return g(v)\n\ndef other() -> int:\n    def apply() -> int:\n        return 1\n\n    return apply()\n\ndef f(n: int) -> int:\n    return apply(abs, n)\n")]
  [TestCase("def f(n: int) -> int:\n    match [n]:\n        case [*rest]:\n            return sorted(rest, key=abs)[0]\n    return 0\n")]
  [TestCase("def square(x: int) -> int:\n    return x * x\n\ndef apply(g, v: int) -> int:\n    return g(v)\n\ndef f(n: int) -> int:\n    return apply(square, n) + apply(lambda x: x > 0, n)\n")]
  [TestCase("def f(n: int) -> int:\n    g = lambda x: x\n    return n\n")]
  public void ACallbackValueBeyondTheSubset_IsRefused(string source)
    => Assert.That(PythonSnippet.Refusals(source), Is.Not.Empty.And.None.Contains("PLY0001"));

}
