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
/// #2059: a function of the import, a nested function or a lambda as a value: held by a variable, returned, stored in a list or a dict and called through what holds it; a returned closure keeps an environment of its own. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonFunctionValueTests {

  private static readonly (string Name, string Source, long Argument, string Expected)[] Cases = [
  ("AGeneratorFunction", "def gen(n: int):\n    yield n\n\n\ndef f(n: int) -> int:\n    g = gen\n    return sum(g(n)) + sum(g(n + 1))\n", 1L, "int 3"),
  ("ChosenIntoALocal", "def add(a: int, b: int) -> int:\n    return a + b\n\n\ndef sub(a: int, b: int) -> int:\n    return a - b\n\n\ndef f(n: int) -> int:\n    op = add if n > 0 else sub\n    return op(n, 2)\n", 5L, "int 7"),
  ("ChosenTheOtherWay", "def add(a: int, b: int) -> int:\n    return a + b\n\n\ndef sub(a: int, b: int) -> int:\n    return a - b\n\n\ndef f(n: int) -> int:\n    op = add if n > 0 else sub\n    return op(n, 2)\n", -1L, "int -3"),
  ("AssignedInBranches", "def add(a: int, b: int) -> int:\n    return a + b\n\n\ndef sub(a: int, b: int) -> int:\n    return a - b\n\n\ndef f(n: int) -> int:\n    if n > 2:\n        op = add\n    else:\n        op = sub\n    return op(10, n)\n", 1L, "int 9"),
  ("ReturnedClosure", "def make(k: int):\n    def scale(x: int) -> int:\n        return x * k\n    return scale\n\n\ndef f(n: int) -> int:\n    triple = make(3)\n    return triple(n) + make(n)(2)\n", 4L, "int 20"),
  ("ReturnedLambda", "def adder(k: int):\n    return lambda x: x + k\n\n\ndef f(n: int) -> int:\n    plus = adder(n)\n    return plus(1) + adder(2)(3)\n", 4L, "int 10"),
  ("OwnEnvironments", "def counter():\n    count = 0\n    def step() -> int:\n        nonlocal count\n        count += 1\n        return count\n    return step\n\n\ndef f(n: int) -> int:\n    c = counter()\n    for _ in range(n):\n        c()\n    d = counter()\n    return c() * 10 + d()\n", 3L, "int 41"),
  ("InAList", "def add(a: int, b: int) -> int:\n    return a + b\n\n\ndef sub(a: int, b: int) -> int:\n    return a - b\n\n\ndef f(n: int) -> int:\n    total = 0\n    for op in [add, sub, add]:\n        total += op(n, 1)\n    return total\n", 5L, "int 16"),
  ("InADict", "def add(a: int, b: int) -> int:\n    return a + b\n\n\ndef sub(a: int, b: int) -> int:\n    return a - b\n\n\ndef f(n: int) -> int:\n    ops = {'+': add, '-': sub}\n    return ops['-'](n, 3) * 10 + ops['+'](n, 1)\n", 2L, "int -7"),
  ("PassedOn", "def add(a: int, b: int) -> int:\n    return a + b\n\n\ndef sub(a: int, b: int) -> int:\n    return a - b\n\n\ndef twice(g, x: int) -> int:\n    return g(g(x, 1), 1)\n\n\ndef f(n: int) -> int:\n    op = sub if n > 9 else add\n    return twice(op, n)\n", 3L, "int 5"),
  ("HeldByAnotherName", "def square(x: int) -> int:\n    return x * x\n\n\ndef pick(g, v: int) -> int:\n    h = g\n    return h(v) + v\n\n\ndef f(n: int) -> int:\n    return pick(square, n)\n", 4L, "int 20"),
  ("KeptInAList", "def square(x: int) -> int:\n    return x * x\n\n\ndef keep(g, v: int) -> int:\n    gs = [g, g]\n    return gs[1](v) + len(gs)\n\n\ndef f(n: int) -> int:\n    return keep(square, n)\n", 4L, "int 18"),
  ("ReturnedArgument", "def square(x: int) -> int:\n    return x * x\n\n\ndef pick(g):\n    return g\n\n\ndef f(n: int) -> int:\n    return pick(square)(n)\n", 4L, "int 16"),
  ("ParameterRebound", "def square(x: int) -> int:\n    return x * x\n\n\ndef cube(x: int) -> int:\n    return x * x * x\n\n\ndef apply(g, v: int) -> int:\n    first = g(v)\n    g = square\n    return first + g(v)\n\n\ndef f(n: int) -> int:\n    return apply(cube, n)\n", 3L, "int 36"),
  ("CapturedByANestedFunction", "def square(x: int) -> int:\n    return x * x\n\n\ndef apply(g, v: int) -> int:\n    def h() -> int:\n        return g(v)\n\n    return h()\n\n\ndef f(n: int) -> int:\n    return apply(square, n)\n", 5L, "int 25"),
  ("CalledFromADisplay", "def square(x: int) -> int:\n    return x * x\n\n\ndef apply(g, v: int) -> int:\n    return g(v)\n\n\ndef twice(g, v: int) -> int:\n    return [apply][0](g, v)\n\n\ndef f(n: int) -> int:\n    return twice(square, n)\n", 6L, "int 36"),
  ("ACalledLambda", "def f(n: int) -> int:\n    return (lambda: n + 1)()\n", 6L, "int 7")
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
    var work = Directory.CreateTempSubdirectory("polypiler-function-values-").FullName;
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

  /// <summary>A generator function is no function value: it stays refused.</summary>
  public void BeyondTheSubset_IsRefused(string source, string named)
    => Assert.That(PythonSnippet.Refusals(source), Has.Some.Contains(named).And.None.Contains("PLY0001"));

}
