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
/// #2133: a method whose name belongs to one of the kinds a variant holds - str, the int family, float -
/// called on a variant: the kind of the value is tested, CPython's <c>AttributeError</c> raised for another,
/// and the call is the typed one of that kind, so code guarded by <c>isinstance</c> runs as written. Every
/// expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonVariantMethodTests {

  private static readonly (string Name, string Source, string Expected)[] Cases = [
  ("GuardedByIsInstance", "def g(v) -> str:\n    if isinstance(v, str):\n        return v.upper()\n    return 'n'\n\n\ndef f(n: int) -> str:\n    return g('ab') + g(n)\n",
    "String ABn"),
  ("TheWrongKindRaises", "def g(v) -> str:\n    try:\n        return v.upper()\n    except AttributeError as e:\n        return str(e)\n\n\ndef f(n: int) -> str:\n    return g('ab') + '|' + g(n) + '|' + g(None) + '|' + g(True)\n",
    "String AB|'int' object has no attribute 'upper'|'NoneType' object has no attribute 'upper'|'bool' object has no attribute 'upper'"),
  ("MethodsOfSeveralResults", "def g(v: int | str) -> str:\n    if isinstance(v, str):\n        head, _, tail = v.partition(',')\n        return str(len(v.split(','))) + head + str(v.startswith('a')) + str(v.find('b')) + tail\n    return '-'\n\n\ndef f(n: int) -> str:\n    return g('a,b') + g(n)\n",
    "String 2aTrue2b-"),
  ("AnIntMethod", "def g(v: int | str | bool) -> str:\n    if isinstance(v, int):\n        return str(len(v.to_bytes(2, 'big'))) + str(v.to_bytes(2, 'big')[1])\n    return 's'\n\n\ndef f(n: int) -> str:\n    return g(n + 6) + g(True) + g('x')\n",
    "String 2721s")
  ];

  private static IEnumerable<TestCaseData> Named(string method)
    => Cases.Select(item => new TestCaseData(item.Source, item.Expected).SetName($"{method}({item.Name})"));

  private static IEnumerable<TestCaseData> Interpreted() => Named(nameof(TheInterpreter_RunsAsCPython));

  private static IEnumerable<TestCaseData> CSharp() => Named(nameof(TheEmittedCSharp_RunsAsCPython));

  private static IEnumerable<TestCaseData> JavaScript() => Named(nameof(TheEmittedJavaScript_OnNode_RunsAsCPython));

  [TestCaseSource(nameof(Interpreted))]
  public void TheInterpreter_RunsAsCPython(string source, string expected)
    => Assert.That(PythonSnippet.Run(source, "f", 1L), Is.EqualTo(expected));

  [TestCaseSource(nameof(CSharp)), Category("Slow")]
  public void TheEmittedCSharp_RunsAsCPython(string source, string expected) {
    var build = GeneratedCSharp.Compile(LegalizedCSharp.Emit(PythonSnippet.Module(source)).Single().Content, false);
    Assert.That(PythonOutcome.Invoked(build.Method("f"), new PythonCall("f", [1L])), Is.EqualTo(expected));
  }

  [TestCaseSource(nameof(JavaScript)), Category("EndToEnd")]
  public void TheEmittedJavaScript_OnNode_RunsAsCPython(string source, string expected) {
    var profile = JavaScriptProfile.Parse("es2022", "esm");
    var text = LegalizedJavaScript.Emit(PythonSnippet.Module(source), profile).Single().Content;
    var work = Directory.CreateTempSubdirectory("polypiler-variant-methods-").FullName;
    try {
      File.WriteAllText(Path.Combine(work, "snippet" + profile.Extension), text);
      File.WriteAllText(Path.Combine(work, "run.mjs"), $"const m = await import(\"./snippet{profile.Extension}\");\nconsole.log(String(m.f(1n)));\n");
      var start = new ProcessStartInfo("node", ["run.mjs"]) { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
      using var process = Process.Start(start)!;
      var output = process.StandardOutput.ReadToEnd();
      var error = process.StandardError.ReadToEnd();
      process.WaitForExit();
      Assert.That(process.ExitCode, Is.Zero, error + text);
      Assert.That("String " + output.TrimEnd('\n', '\r'), Is.EqualTo(expected), text);
    } finally {
      Directory.Delete(work, true);
    }
  }

  /// <summary>A name several kinds have, a method no kind has, and one of a kind the frontend does not import, stay refused by name.</summary>
  [TestCase("def g(v) -> int:\n    return v.count('a')\n\n\ndef f(n: int) -> int:\n    return g('aa') + g(n)\n", "PLY1820", "'count'")]
  [TestCase("def g(v) -> int:\n    return v.index('a')\n\n\ndef f(n: int) -> int:\n    return g('aa') + g(n)\n", "PLY1820", "'index'")]
  [TestCase("def g(v) -> int:\n    return v.nothing()\n\n\ndef f(n: int) -> int:\n    return g('aa') + g(n)\n", "PLY1820", "'nothing'")]
  [TestCase("def g(v: float | str) -> str:\n    return v.hex()\n\n\ndef f(n: int) -> str:\n    return g(1.5) + g('a')\n", "PLY1822", "'hex'")]
  public void BeyondTheSubset_IsRefused(string source, string code, string named)
    => Assert.That(PythonSnippet.Refusals(source), Has.Some.Contains(code).And.Some.Contains(named).And.None.Contains("PLY0001"));

}
