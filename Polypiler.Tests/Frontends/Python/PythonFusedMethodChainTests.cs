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
/// #1971: a sequence chain fused out of a method is a function whose name every backend can declare, so a method that reads a generator into a list runs as JavaScript too. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonFusedMethodChainTests {

  private static readonly (string Name, string Source, long Argument, string Expected)[] Cases = [
  ("MethodReadsAGenerator", "def gen(n: int):\n    for i in range(n):\n        yield i\n\n\nclass Box:\n    def __init__(self, n: int):\n        self.items = list(gen(n))\n\n\ndef f(n: int) -> int:\n    return len(Box(n).items)\n", 3L, "int 3"),
  ("MethodOfAMethod", "def gen(n: int):\n    for i in range(n):\n        yield i\n\n\nclass Box:\n    def __init__(self, n: int):\n        self.n = n\n\n    def total(self) -> int:\n        return sum(list(gen(self.n))) + len(list(gen(2)))\n\n\ndef f(n: int) -> int:\n    return Box(n).total()\n", 4L, "int 8"),
  ("FunctionReadsAGenerator", "def gen(n: int):\n    for i in range(n):\n        yield i\n\n\ndef f(n: int) -> int:\n    return len(list(gen(n)))\n", 5L, "int 5")
  ];

  private static IEnumerable<TestCaseData> Named(string method)
    => Cases.Select(item => new TestCaseData(item.Source, item.Argument, item.Expected).SetName($"{method}({item.Name})"));

  private static IEnumerable<TestCaseData> Interpreted() => Named(nameof(TheInterpreter_RunsAsCPython));

  private static IEnumerable<TestCaseData> CSharp() => Named(nameof(TheEmittedCSharp_RunsAsCPython));

  private static IEnumerable<TestCaseData> JavaScript() => Named(nameof(TheEmittedJavaScript_OnNode_RunsAsCPython));

  private static IEnumerable<TestCaseData> Declared() => Named(nameof(TheEmittedJavaScript_DeclaresIdentifiers));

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
    var work = Directory.CreateTempSubdirectory("polypiler-fused-method-").FullName;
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

  /// <summary>Every function the emitted JavaScript declares has a name JavaScript can declare; the chain of a free function keeps the name of its function.</summary>
  [TestCaseSource(nameof(Declared))]
  public void TheEmittedJavaScript_DeclaresIdentifiers(string source, long argument, string expected) {
    var text = LegalizedJavaScript.Emit(PythonSnippet.Module(source), JavaScriptProfile.Parse("es2022", "esm")).Single().Content;
    var declared = System.Text.RegularExpressions.Regex.Matches(text, @"^(?:export )?function\*? ([^\s(]+)\(", System.Text.RegularExpressions.RegexOptions.Multiline).Select(match => match.Groups[1].Value).ToList();
    Assert.That(declared, Has.Some.Contains("$ToList").And.All.Matches(@"^[A-Za-z_$][\w$]*$"));
    if (!source.Contains("class", System.StringComparison.Ordinal))
      Assert.That(declared, Has.Member("f$ToList"));
  }

}
