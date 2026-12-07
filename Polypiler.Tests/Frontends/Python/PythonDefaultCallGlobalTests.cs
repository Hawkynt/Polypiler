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
/// #2018: a default that calls a function or a class of the module is evaluated once, where the def runs, into a hidden variable of the module that every call without the argument reads. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonDefaultCallGlobalTests {

  private static readonly (string Name, string Source, long Argument, string Expected)[] Cases = [
  ("AnInt", "def g() -> int:\n    return 40\n\n\ndef h(n: int, d: int = g()) -> int:\n    return n + d\n\n\ndef f(n: int) -> int:\n    return h(n) + h(n, 1)\n", 2L, "int 45"),
  ("AStrOfACallWithArguments", "def g(k: int) -> str:\n    return 'ab' * k\n\n\ndef h(n: int, d: str = g(2) + '!') -> str:\n    return d * n\n\n\ndef f(n: int) -> str:\n    return h(n)\n", 2L, "String abab!abab!"),
  ("AListSharedByEveryCall", "def make() -> list[int]:\n    made: list[int] = []\n    return made\n\n\ndef h(n: int, d: list[int] = make()) -> int:\n    d.append(n)\n    return len(d)\n\n\ndef f(n: int) -> int:\n    total = 0\n    for i in range(n):\n        total += h(i)\n    return total\n", 4L, "int 10"),
  ("AListSharedNeverAsked", "def make() -> list[int]:\n    made: list[int] = []\n    return made\n\n\ndef h(n: int, d: list[int] = make()) -> int:\n    d.append(n)\n    return len(d)\n\n\ndef f(n: int) -> int:\n    total = 0\n    for i in range(n):\n        total += h(i)\n    return total\n", 0L, "int 0"),
  ("AnObjectSharedByEveryCall", "class Box:\n    def __init__(self, v: int):\n        self.v = v\n\n\ndef h(n: int, b: Box = Box(3)) -> int:\n    b.v += n\n    return b.v\n\n\ndef f(n: int) -> int:\n    total = 0\n    for i in range(n):\n        total += h(i)\n    return total\n", 4L, "int 22"),
  ("OfAMethod", "def g() -> int:\n    return 7\n\n\nclass C:\n    def m(self, n: int, d: int = g()) -> int:\n        return n * d\n\n\ndef f(n: int) -> int:\n    return C().m(n)\n", 3L, "int 21"),
  ("KeywordOnlyAndInsideAnExpression", "def g() -> int:\n    return 5\n\n\ndef h(n: int, *, d: int = 1 + g(), e: int = g() * 2) -> int:\n    return n + d + e\n\n\ndef f(n: int) -> int:\n    return h(n) + h(n, e=0)\n", 1L, "int 24"),
  ("OfADataclassField", "from dataclasses import dataclass\n\n\ndef g() -> int:\n    return 9\n\n\n@dataclass\nclass P:\n    x: int\n    y: int = g()\n\n\ndef f(n: int) -> int:\n    return P(n).y + P(n, 1).y\n", 2L, "int 10"),
  ("ReadingAModuleConstant", "K = 6\n\n\ndef g() -> int:\n    return K * 2\n\n\ndef h(n: int, d: int = g()) -> int:\n    return n + d\n\n\ndef f(n: int) -> int:\n    return h(n)\n", 1L, "int 13"),
  ("OfAFunctionNamedLikeTheInitializer", "def __defaults() -> int:\n    return 3\n\n\ndef h(n: int, d: int = __defaults()) -> int:\n    return n + d\n\n\ndef f(n: int) -> int:\n    return h(n)\n", 1L, "int 4")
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
    var work = Directory.CreateTempSubdirectory("polypiler-default-global-").FullName;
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

  /// <summary>A default whose call reads or writes a module variable, raises at import, or belongs to a nested function is refused by name.</summary>
  [TestCase("def g() -> tuple[int, int]:\n    return (3, 4)\n\n\ndef h(n: int, d: tuple[int, int] = g()) -> int:\n    return n * d[0] + d[1]\n\n\ndef f(n: int) -> int:\n    return h(n)\n", "statement 'the default of parameter 'd' of the type tuple[int, int], which calls code of the module,'")]
  [TestCase("def g() -> int:\n    return 2\n\n\ndef f(n: int) -> int:\n    def h(d: int = g()) -> int:\n        return d\n    return h()\n", "statement 'call of g in the default of parameter 'd', which runs code of the module where the def runs,'")]
  [TestCase("calls = 0\n\n\ndef g() -> int:\n    global calls\n    calls += 1\n    return calls\n\n\ndef f(n: int, d: int = g()) -> int:\n    return n + d\n", "which calls code that reads or writes a variable of the module")]
  [TestCase("calls = 0\n\n\ndef k() -> int:\n    global calls\n    calls += 1\n    return calls\n\n\ndef g() -> int:\n    return k()\n\n\ndef f(n: int, d: int = g()) -> int:\n    return n + d\n", "statement 'the default of parameter 'd', which calls code that reads or writes a variable of the module,'")]
  [TestCase("def g() -> int:\n    return 1 // 0\n\n\ndef f(n: int, d: int = g()) -> int:\n    return n + d\n", "which raises ZeroDivisionError when the module is imported")]
  [TestCase("def g() -> int:\n    return 2\n\n\ndef z() -> int:\n    return 1 // 0\n\n\ndef h(n: int, d: int = g()) -> int:\n    return n + d\n\n\ndef f(n: int, e: int = z()) -> int:\n    return h(n) + e\n", "statement 'the default of parameter 'e', which raises ZeroDivisionError when the module is imported,'")]
  public void BeyondTheSubset_IsRefused(string source, string named)
    => Assert.That(PythonSnippet.Refusals(source), Has.Some.Contains(named).And.None.Contains("PLY0001"));

}
