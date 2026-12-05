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
/// #1933: <c>object</c> as the one base of a class is the same as no base: <c>class C(object):</c> of a plain class and of a dataclass. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonObjectBaseTests {

  private static readonly (string Name, string Source, long Argument, string Expected)[] Cases = [
  ("PlainClass", "class Counter(object):\n    def __init__(self, start: int) -> None:\n        self.n = start\n\n    def bump(self) -> int:\n        self.n += 1\n        return self.n\n\ndef f(n: int) -> int:\n    c = Counter(n)\n    c.bump()\n    return c.bump()\n", 3L, "int 5"),
  ("Dataclass", "from dataclasses import dataclass\n\n@dataclass\nclass Point(object):\n    x: int\n    y: int = 2\n\ndef f(n: int) -> int:\n    return Point(n).x * 10 + Point(n).y + (Point(n) == Point(n, 2)) * 100\n", 4L, "int 142"),
  ("NameOfTheClass", "class Box(object):\n    def __init__(self, v: int) -> None:\n        self.v = v\n\ndef f(n: int) -> str:\n    return type(Box(n)).__name__ + str(Box(n).v)\n", 7L, "String Box7")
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
    var work = Directory.CreateTempSubdirectory("polypiler-object-").FullName;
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

  /// <summary><c>object</c> bound by the module to something else is no longer the built-in, and stays a base the subset refuses.</summary>
  [TestCase("class Thing:\n    pass\n\nobject = Thing\n\nclass C(object):\n    pass\n\ndef f(n: int) -> int:\n    return n\n")]
  [TestCase("class C(object, object):\n    pass\n\ndef f(n: int) -> int:\n    return n\n")]
  [TestCase("def object() -> int:\n    return 1\n\nclass C(object):\n    pass\n\ndef f(n: int) -> int:\n    return n\n")]
  [TestCase("from os import sep as object\n\nclass C(object):\n    pass\n\ndef f(n: int) -> int:\n    return n\n")]
  [TestCase("object = 1\n\nclass C(object):\n    pass\n\ndef f(n: int) -> int:\n    return n\n")]
  public void BeyondTheSubset_IsRefused(string source)
    => Assert.That(PythonSnippet.Refusals(source), Is.Not.Empty.And.None.Contains("PLY0001"));

}
