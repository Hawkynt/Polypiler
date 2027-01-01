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
/// #2066: a call through a module-level name that holds a function value - a constant (<c>HANDLER = add</c>),
/// a lambda, and a variable that functions rebind through <c>global</c> - which the module's initializer
/// gives its value once the functions are typed. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonModuleFunctionValueTests {

  private const string Background = "def add(a: int, b: int) -> int:\n    return a + b\n\n\ndef sub(a: int, b: int) -> int:\n    return a - b\n\n\nHANDLER = add\ncurrent = add\n\n\ndef use(kind: str) -> None:\n    global current\n    current = sub if kind == \"-\" else add\n\n\ndef f(n: int) -> int:\n    first = HANDLER(n, 1)\n    use(\"-\")\n    second = current(n, 1)\n    use(\"+\")\n    return first * 100 + second * 10 + current(n, 1)\n";

  private static readonly (string Name, string Source, long Argument, string Expected)[] Cases = [
  ("AConstantAndAGlobalRebound", Background, 4L, "int 535"),
  ("TheResultCrossesZero", Background, 0L, "int 91"),
  ("ADictAndALambdaOfTheModule", "def add(a: int, b: int) -> int:\n    return a + b\n\n\ndef sub(a: int, b: int) -> int:\n    return a - b\n\n\nOPS = {'+': add, '-': sub}\nSQUARE = lambda x: x * x\n\n\ndef f(n: int) -> int:\n    return OPS['+'](n, 1) * 100 + OPS['-'](n, 1) * 10 + SQUARE(n)\n", 4L, "int 546"),
  ("ADictAndALambdaAtZero", "def add(a: int, b: int) -> int:\n    return a + b\n\n\ndef sub(a: int, b: int) -> int:\n    return a - b\n\n\nOPS = {'+': add, '-': sub}\nSQUARE = lambda x: x * x\n\n\ndef f(n: int) -> int:\n    return OPS['+'](n, 1) * 100 + OPS['-'](n, 1) * 10 + SQUARE(n)\n", 0L, "int 90"),
  ("ReboundBetweenCalls", "def add(a: int, b: int) -> int:\n    return a + b\n\n\ndef sub(a: int, b: int) -> int:\n    return a - b\n\n\ncurrent = add\ncount = 0\n\n\ndef flip() -> None:\n    global current, count\n    count += 1\n    current = sub if count % 2 == 1 else add\n\n\ndef f(n: int) -> int:\n    total = 0\n    for _ in range(n):\n        total = total * 10 + current(n, 1)\n        flip()\n    return total\n", 3L, "int 424"),
  ("NeverCalled", "def add(a: int, b: int) -> int:\n    return a + b\n\n\ndef sub(a: int, b: int) -> int:\n    return a - b\n\n\ncurrent = add\ncount = 0\n\n\ndef flip() -> None:\n    global current, count\n    count += 1\n    current = sub if count % 2 == 1 else add\n\n\ndef f(n: int) -> int:\n    total = 0\n    for _ in range(n):\n        total = total * 10 + current(n, 1)\n        flip()\n    return total\n", 0L, "int 0")
  ];

  /// <summary>A module constant of another type called stays refused (PLY1802).</summary>
  [Test]
  public void AModuleConstantOfAnotherTypeCalled_IsRefused()
    => Assert.That(PythonSnippet.Refusals("square = 1\n\ndef f(n: int) -> int:\n    return square(n)\n"),
      Has.Some.Contains("PLY1802").And.Some.Contains("a call of a value of the type int").And.None.Contains("PLY0001"));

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
    var work = Directory.CreateTempSubdirectory("polypiler-module-function-values-").FullName;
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

}
