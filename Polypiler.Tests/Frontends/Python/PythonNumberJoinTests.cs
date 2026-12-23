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
/// #2010: a place that receives numbers of two types keeps each value's own type, as a variant, instead of converting the narrower to the wider: True stays True, 1 stays 1. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonNumberJoinTests {

  private static readonly (string Name, string Source, long Argument, string Expected)[] Cases = [
  ("ABoolThenAnInt", "def f(n: int) -> str:\n    x = True\n    s = repr(x)\n    x = n\n    return s + ' ' + repr(x)\n", 5L, "String True 5"),
  ("AnIntThenAFloat", "def f(n: int) -> str:\n    x = n\n    s = repr(x)\n    x = 0.5\n    return s + ' ' + repr(x)\n", 3L, "String 3 0.5"),
  ("ALoopThatNeverRuns", "def f(n: int) -> str:\n    total = 0\n    for i in range(n):\n        total += 0.5\n    return repr(total)\n", 0L, "String 0"),
  ("ALoopThatRuns", "def f(n: int) -> str:\n    total = 0\n    for i in range(n):\n        total += 0.5\n    return repr(total)\n", 2L, "String 1.0"),
  ("AParameterCalledWithBoth", "def show(v) -> str:\n    return repr(v)\n\n\ndef f(n: int) -> str:\n    return show(n) + ' ' + show(n / 2)\n", 3L, "String 3 1.5"),
  ("AResultOfBothInt", "def pick(n: int):\n    if n > 2:\n        return n\n    return 0.5\n\n\ndef f(n: int) -> str:\n    return repr(pick(n))\n", 4L, "String 4"),
  ("AResultOfBothFloat", "def pick(n: int):\n    if n > 2:\n        return n\n    return 0.5\n\n\ndef f(n: int) -> str:\n    return repr(pick(n))\n", 1L, "String 0.5"),
  ("AModuleVariableKept", "level = 1\n\n\ndef raise_level(n: int) -> None:\n    global level\n    if n > 2:\n        level = 2.5\n\n\ndef f(n: int) -> str:\n    raise_level(n)\n    return repr(level)\n", 1L, "String 1"),
  ("AModuleVariableRaised", "level = 1\n\n\ndef raise_level(n: int) -> None:\n    global level\n    if n > 2:\n        level = 2.5\n\n\ndef f(n: int) -> str:\n    raise_level(n)\n    return repr(level)\n", 3L, "String 2.5"),
  ("AGeneratorOfBoth", "def gen(n: int):\n    yield n\n    yield n / 4\n\n\ndef f(n: int) -> str:\n    return ' '.join([repr(v) for v in gen(n)])\n", 2L, "String 2 0.5"),
  ("OneNumberTypeStaysItself", "def f(n: int) -> str:\n    x = 1\n    x = n * 2\n    return repr(x + 1)\n", 3L, "String 7"),
  ("ArithmeticOfABoolKept", "def f(n: int) -> str:\n    x = True\n    if n > 1:\n        x = n\n    return repr(x + 1) + ' ' + repr(x * 2.5)\n", 0L, "String 2 2.5"),
  ("ArithmeticOfAnIntAssigned", "def f(n: int) -> str:\n    x = True\n    if n > 1:\n        x = n\n    return repr(x + 1) + ' ' + repr(x * 2.5)\n", 3L, "String 4 7.5")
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
    var work = Directory.CreateTempSubdirectory("polypiler-number-join-").FullName;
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
