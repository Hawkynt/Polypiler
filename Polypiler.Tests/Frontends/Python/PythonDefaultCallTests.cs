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
/// #1380: a default runs where the def runs: one of constants and of built-in calls is evaluated once, one that calls a function or a class of the module is refused by name, never a crash. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonDefaultCallTests {

  private static readonly (string Name, string Source, long Argument, string Expected)[] Cases = [
  ("ABuiltInCall", "def h(n: int, d: int = abs(-3)) -> int:\n    return n + d\n\n\ndef f(n: int) -> int:\n    return h(n)\n", 4L, "int 7"),
  ("AnEnumByValue", "from enum import Enum\n\n\nclass E(Enum):\n    A = 1\n    B = 2\n\n\ndef h(n: int, e: E = E(2)) -> int:\n    return n + e.value\n\n\ndef f(n: int) -> int:\n    return h(n)\n", 1L, "int 3"),
  ("AKeywordOnlyBuiltInCall", "def h(n: int, *, d: str = str(12)) -> str:\n    return d * n\n\n\ndef f(n: int) -> str:\n    return h(n)\n", 2L, "String 1212")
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
    var work = Directory.CreateTempSubdirectory("polypiler-default-call-").FullName;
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

  /// <summary>A default that calls a function or a class of the module is refused by name (PLY1810), never a crash.</summary>
  [TestCase("def g() -> list[int]:\n    return [1, 2]\n\n\ndef f(d: list[int] = g()) -> int:\n    return len(d)\n", "statement 'call of g in the default of parameter 'd', which runs code of the module where the def runs,'")]
  [TestCase("def g() -> int:\n    return 2\n\n\ndef f(n: int, d: int = g()) -> int:\n    return n + d\n", "statement 'call of g in the default of parameter 'd', which runs code of the module where the def runs,'")]
  [TestCase("def g() -> int:\n    return 2\n\n\ndef f(n: int, d: int = 1 + g()) -> int:\n    return n + d\n", "statement 'call of g in the default of parameter 'd', which runs code of the module where the def runs,'")]
  [TestCase("def g() -> int:\n    return 2\n\n\ndef f(n: int, *, d: int = g()) -> int:\n    return n + d\n", "statement 'call of g in the default of parameter 'd', which runs code of the module where the def runs,'")]
  [TestCase("def g() -> int:\n    return 2\n\n\nclass C:\n    def m(self, d: int = g()) -> int:\n        return d\n\n\ndef f(n: int) -> int:\n    return C().m()\n", "statement 'call of g in the default of parameter 'd', which runs code of the module where the def runs,'")]
  [TestCase("def g() -> int:\n    return 2\n\n\ndef f(n: int) -> int:\n    def h(d: int = g()) -> int:\n        return d\n    return h()\n", "statement 'call of g in the default of parameter 'd', which runs code of the module where the def runs,'")]
  [TestCase("from dataclasses import dataclass\n\n\ndef g() -> int:\n    return 2\n\n\n@dataclass\nclass P:\n    d: int = g()\n\n\ndef f(n: int) -> int:\n    return P().d\n", "statement 'call of g in the default of parameter 'd', which runs code of the module where the def runs,'")]
  [TestCase("class Q:\n    def __init__(self) -> None:\n        self.v = 1\n\n\ndef f(n: int, d: int = Q().v) -> int:\n    return n + d\n", "statement 'call of Q in the default of parameter 'd', which runs code of the module where the def runs,'")]
  public void BeyondTheSubset_IsRefused(string source, string named)
    => Assert.That(PythonSnippet.Refusals(source), Has.Some.Contains(named).And.None.Contains("PLY0001"));

}
