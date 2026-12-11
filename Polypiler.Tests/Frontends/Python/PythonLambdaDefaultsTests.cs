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
/// #2065: lambdas with defaults, <c>*args</c> and <c>**kwargs</c> as values and as callbacks - a default
/// evaluated once where the lambda is made, each lambda of a comprehension keeping its own, and a call
/// through the value leaving it out, giving it by position or by keyword. Every expected value is what
/// CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonLambdaDefaultsTests {

  private const string Background = "def f(n: int) -> int:\n    adders = [lambda x, k=k: x + k for k in range(3)]\n    return sum(a(n) for a in adders)\n\n\ndef g(n: int) -> int:\n    total = lambda *xs: sum(xs)\n    return total() + total(n) + total(n, 1, 2)\n\n\ndef h(n: int) -> int:\n    scale = lambda x, by=2: x * by\n    return scale(n) + scale(n, by=3) + scale(n, 10)\n\n\ndef apply(op, v: int) -> int:\n    return op(v)\n\n\ndef j(n: int) -> int:\n    return apply(lambda x, y=5: x + y, n)\n\n\ndef kw(n: int) -> int:\n    pick = lambda **opts: len(opts)\n    return pick() + pick(a=n, b=2)\n";

  private static readonly (string Name, string Function, long Argument, string Expected)[] Cases = [
  ("ADefaultForEachLambdaOfAComprehension", "f", 4L, "int 15"),
  ("EveryDefaultDiffersTheArgumentIsZero", "f", 0L, "int 3"),
  ("ArgsOfNoneOneAndThree", "g", 4L, "int 11"),
  ("LeftOutByKeywordAndByPosition", "h", 4L, "int 60"),
  ("ADefaultInACallback", "j", 4L, "int 9"),
  ("KwargsEmptyAndOfTwo", "kw", 1L, "int 2")
  ];

  /// <summary>A call through a value with more arguments than the lambda takes, which raises TypeError in CPython, is refused by name.</summary>
  [TestCase("def f(n: int) -> int:\n    scale = lambda x, by=2: x * by\n    return scale(n, 2, 3)\n", "3 arguments for a function of 2")]
  [TestCase("def f(n: int) -> int:\n    scale = lambda x, by=2: x * by\n    return scale(n) + scale(by=n)\n", "the argument x left out")]
  [TestCase("def f(n: int) -> int:\n    scale = lambda x, by=2: x * by\n    return scale(n, z=1)\n", "the keyword z, which no parameter takes")]
  [TestCase("def f(n: int) -> int:\n    scale = lambda x, by=2: x * by\n    return scale(n, x=1)\n", "the argument x given twice")]
  [TestCase("def f(n: int) -> int:\n    g = lambda x, /, y=1: x + y\n    return g(n)\n", "positional-only or keyword-only")]
  public void ACallCPythonRefuses_IsRefused(string source, string named)
    => Assert.That(PythonSnippet.Refusals(source), Has.Some.Contains(named).And.None.Contains("PLY0001"));

  private static IEnumerable<TestCaseData> Named(string method)
    => Cases.Select(item => new TestCaseData(Background, item.Function, item.Argument, item.Expected).SetName($"{method}({item.Name})"));

  private static IEnumerable<TestCaseData> Interpreted() => Named(nameof(TheInterpreter_RunsAsCPython));

  private static IEnumerable<TestCaseData> CSharp() => Named(nameof(TheEmittedCSharp_RunsAsCPython));

  private static IEnumerable<TestCaseData> JavaScript() => Named(nameof(TheEmittedJavaScript_OnNode_RunsAsCPython));

  [TestCaseSource(nameof(Interpreted))]
  public void TheInterpreter_RunsAsCPython(string source, string function, long argument, string expected)
    => Assert.That(PythonSnippet.Run(source, function, argument), Is.EqualTo(expected));

  [TestCaseSource(nameof(CSharp)), Category("Slow")]
  public void TheEmittedCSharp_RunsAsCPython(string source, string function, long argument, string expected) {
    var build = GeneratedCSharp.Compile(LegalizedCSharp.Emit(PythonSnippet.Module(source)).Single().Content, false);
    Assert.That(PythonOutcome.Invoked(build.Method(function), new PythonCall(function, [argument])), Is.EqualTo(expected));
  }

  [TestCaseSource(nameof(JavaScript)), Category("EndToEnd")]
  public void TheEmittedJavaScript_OnNode_RunsAsCPython(string source, string function, long argument, string expected) {
    var profile = JavaScriptProfile.Parse("es2022", "esm");
    var text = LegalizedJavaScript.Emit(PythonSnippet.Module(source), profile).Single().Content;
    var work = Directory.CreateTempSubdirectory("polypiler-lambda-defaults-").FullName;
    try {
      File.WriteAllText(Path.Combine(work, "snippet" + profile.Extension), text);
      File.WriteAllText(Path.Combine(work, "run.mjs"), $"const m = await import(\"./snippet{profile.Extension}\");\nconsole.log(String(m.{function}({argument}n)));\n");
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
