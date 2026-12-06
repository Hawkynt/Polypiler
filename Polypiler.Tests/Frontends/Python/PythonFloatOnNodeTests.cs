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
/// #1974: the floating-point operations of a Python module run on node through the same legalization the command line applies, so str(), division and the conversions of floats give CPython's text. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonFloatOnNodeTests {

  private static readonly (string Name, string Source, long Argument, string Expected)[] Cases = [
  ("StrOfAFloat", "def f(n: int) -> str:\n    return str(n / 2)\n", 3L, "String 1.5"),
  ("StrOfAWholeFloat", "def f(n: int) -> str:\n    return str(n / 2)\n", 4L, "String 2.0"),
  ("StrOfASum", "def f(n: int) -> str:\n    return str(0.1 * n + 0.2)\n", 1L, "String 0.30000000000000004"),
  ("StrOfALargeFloat", "def f(n: int) -> str:\n    return str(10.0 ** (n + 15))\n", 5L, "String 1e+20"),
  ("StrOfNegativeZero", "def f(n: int) -> str:\n    return str(-0.0 * n)\n", 1L, "String -0.0"),
  ("ProductOfAnIntAndAFloat", "def f(n: int) -> str:\n    return str(n * 0.5)\n", 5L, "String 2.5"),
  ("FloatCompared", "def f(n: int) -> str:\n    return str(n / 3 > 1)\n", 4L, "String True"),
  ("FloorOfAQuotient", "def f(n: int) -> int:\n    return int(n / 3)\n", 10L, "int 3")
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
    var work = Directory.CreateTempSubdirectory("polypiler-float-node-").FullName;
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
