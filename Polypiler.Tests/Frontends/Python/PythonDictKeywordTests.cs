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
/// #2058: dict(k=v, ...) and dict(mapping, k=v, ...): a dict of str keys, the mapping copied first and each keyword stored after it in source order. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonDictKeywordTests {

  private static readonly (string Name, string Source, long Argument, string Expected)[] Cases = [
  ("KeywordsOnly", "def f(n: int) -> str:\n    o = dict(a='x', b='y')\n    return o['b'] * n + str(len(o))\n", 2L, "String yy2"),
  ("MappingAndKeywords", "def f(n: int) -> int:\n    d = dict({'a': 1}, b=n)\n    return d['a'] + d['b']\n", 5L, "int 6"),
  ("KeywordOverridesTheMapping", "def f(n: int) -> int:\n    base = {'a': 1, 'c': 3}\n    d = dict(base, a=n)\n    return d['a'] * 10 + base['a'] + len(d)\n", 2L, "int 23"),
  ("OneKeyword", "def f(n: int) -> int:\n    d = dict(k=n)\n    return d['k'] + len(d)\n", 4L, "int 5"),
  ("KeysInOrder", "def f(n: int) -> str:\n    d = dict(z=1, a=2, m=n)\n    return ','.join([k for k in d])\n", 3L, "String z,a,m"),
  ("ValuesOfSeveralTypes", "def f(n: int) -> str:\n    d = dict(a=n, b='x', c=True)\n    return str(d['a']) + str(d['b']) + str(d['c'])\n", 7L, "String 7xTrue"),
  ("EvaluatedInOrder", "def note(log: list[str], s: str) -> int:\n    log.append(s)\n    return len(log)\n\n\ndef f(n: int) -> str:\n    log: list[str] = []\n    d = dict({'m': note(log, 'm')}, a=note(log, 'a'), b=note(log, 'b'))\n    return ''.join(log) + str(d['b'] + n)\n", 0L, "String mab3")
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
    var work = Directory.CreateTempSubdirectory("polypiler-dict-keywords-").FullName;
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

  /// <summary>A mapping whose keys are not strs would mix the key types; dict(**other) stays refused.</summary>
  [TestCase("def f(n: int) -> int:\n    d = dict({'a': [1]}, b=n)\n    return len(d)\n", "PLY1801")]
  [TestCase("def f(n: int) -> int:\n    d = dict({1: 1}, b=n)\n    return len(d)\n", "PLY1842")]
  [TestCase("def f(n: int) -> int:\n    o = {'a': 1}\n    d = dict(**o)\n    return len(d)\n", "dict(**o)")]
  public void BeyondTheSubset_IsRefused(string source, string named)
    => Assert.That(PythonSnippet.Refusals(source), Has.Some.Contains(named).And.None.Contains("PLY0001"));

}
