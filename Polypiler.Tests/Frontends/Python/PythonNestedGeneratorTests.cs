using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Precomputed.Support;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// #1883: a generator function nested in another, lifted to a function of the module whose first
/// parameters are the variables it captures. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonNestedGeneratorTests {

  private static readonly (string Name, string Source, long Argument, string Expected)[] Cases = [
    ("Captured", "def f(n: int) -> int:\n    def gen():\n        i = 0\n        while i < n:\n            yield i * i\n            i += 1\n    return sum(gen())\n", 4L, "int 14"),
    ("ParameterAndCapture", "def f(n: int) -> int:\n    k = n * 2\n    def gen(m: int):\n        for i in range(m):\n            yield i + k\n    return sum(gen(3)) + sum(gen(2))\n", 1L, "int 14"),
    ("NoCapture", "def f(n: int) -> int:\n    def gen():\n        yield 1\n        yield n * 0 + 2\n    t = 0\n    for v in gen():\n        t = t * 10 + v\n    return t\n", 3L, "int 12"),
    ("WithTry", "def f(n: int) -> int:\n    xs = [5, 0, n]\n    def gen():\n        for x in xs:\n            try:\n                yield 10 // x\n            except ZeroDivisionError:\n                yield -1\n    t = 0\n    for v in gen():\n        t = t * 100 + v + 10\n    return t\n", 2L, "int 120915"),
    ("Next", "def f(n: int) -> int:\n    def gen():\n        yield n\n        yield n + 1\n    it = gen()\n    a = next(it)\n    return a * 10 + next(it)\n", 3L, "int 34")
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
    var module = PythonSnippet.Module(source);
    var build = GeneratedCSharp.Compile(CSharpEmitter.Emit(module, CSharpProfile.Default).Single().Content, false);
    Assert.That(PythonOutcome.Invoked(build.Method("f"), new PythonCall("f", [argument])), Is.EqualTo(expected));
  }

  [TestCaseSource(nameof(JavaScript)), Category("EndToEnd")]
  public void TheEmittedJavaScript_OnNode_RunsAsCPython(string source, long argument, string expected) {
    var profile = JavaScriptProfile.Parse("es2022", "esm");
    var text = JavaScriptEmitter.Emit(PythonSnippet.Module(source), profile).Single().Content;
    var work = Directory.CreateTempSubdirectory("polypiler-nested-").FullName;
    try {
      File.WriteAllText(Path.Combine(work, "nested" + profile.Extension), text);
      File.WriteAllText(Path.Combine(work, "run.mjs"), $"const m = await import(\"./nested{profile.Extension}\");\nconsole.log(String(m.f({argument}n)));\n");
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

  /// <summary>A nested generator whose captured values could change before it runs, or that needs the functions beside it, stays refused by name.</summary>
  [TestCase("def f(n: int) -> int:\n    def gen():\n        yield n\n    n = 5\n    return sum(gen())\n", "(a nested generator over a variable assigned after it: #760)")]
  [TestCase("def f(n: int) -> int:\n    def gen():\n        nonlocal n\n        n += 1\n        yield n\n    return sum(gen())\n", "(a nested generator that assigns a variable of the function around it: #760)")]
  [TestCase("def f(n: int) -> int:\n    def h() -> int:\n        return n\n\n    def gen():\n        yield h()\n    return sum(gen())\n", "(a nested generator that calls a function nested beside it: #760)")]
  [TestCase("def f(n: int) -> int:\n    def g() -> int:\n        def gen():\n            yield n\n        return sum(gen())\n    return g()\n", "(a nested generator over a variable of a function further out: #760)")]
  public void NestedGenerators_ThatCannotBeLifted_AreRefused(string source, string reason)
    => Assert.That(PythonSnippet.Refusals(source), Has.Some.Contains(reason));

}
