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
/// #2134: <c>str</c> and <c>repr</c> of a list, in f-strings, <c>%</c> and <c>format</c> too, are CPython's
/// <c>list_repr</c>: <c>[</c>, the <c>repr</c> of each item joined by <c>, </c>, <c>]</c>, for items of any
/// type the frontend can <c>repr</c>. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonListReprTests {

  private static readonly (string Name, string Source, string Expected)[] Cases = [
  ("Ints", "def f(n: int) -> str:\n    return str([n, 2]) + repr([n])\n",
    "String [1, 2][1]"),
  ("QuotedStrs", "def f(n: int) -> str:\n    return str(['a' * n, \"b'\", 'c\"d', 'e\\n'])\n",
    "String ['a', \"b'\", 'c\"d', 'e\\n']"),
  ("Nested", "def f(n: int) -> str:\n    return str([[n], []])\n",
    "String [[1], []]"),
  ("FloatsInAnFString", "def f(n: int) -> str:\n    return f'{[1.5, 2.0 * n, 1e20]}'\n",
    "String [1.5, 2.0, 1e+20]"),
  ("Bools", "def f(n: int) -> str:\n    return str([n > 0, n < 0])\n",
    "String [True, False]"),
  ("AnEmptyList", "def f(n: int) -> str:\n    xs: list[int] = []\n    return str(xs) + repr(xs)\n",
    "String [][]"),
  ("OneElement", "def f(n: int) -> str:\n    return str([n])\n",
    "String [1]"),
  ("ReprConversionInAnFString", "def f(n: int) -> str:\n    return f'{[n]!r}|{[\"x\"]}'\n",
    "String [1]|['x']"),
  ("Variants", "def k(v) -> str:\n    return str([v, v])\n\n\ndef f(n: int) -> str:\n    return k(n) + k('a') + k(2.5)\n",
    "String [1, 1]['a', 'a'][2.5, 2.5]"),
  ("BigInts", "def f(n: int) -> str:\n    return str([n << 70, -n])\n",
    "String [1180591620717411303424, -1]"),
  ("Format", "def f(n: int) -> str:\n    return '{} {!r}'.format([n], ['q'])\n",
    "String [1] ['q']")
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
    var work = Directory.CreateTempSubdirectory("polypiler-listrepr-").FullName;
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

  /// <summary>A list of items that have no <c>repr</c> the frontend gives stays refused, naming the item's type.</summary>
  [TestCase("class A:\n    pass\n\n\ndef g(n: int) -> str:\n    return str([A()])\n", "PLY1802", "repr() of an object of A, whose class defines no __repr__")]
  [TestCase("from enum import Enum\n\n\nclass C(Enum):\n    A = 1\n\n\ndef g(n: int) -> str:\n    return str([C.A])\n", "PLY1822", "repr() of a value of the type C")]
  [TestCase("def g(n: int) -> str:\n    return str([b'a'])\n", "PLY1822", "repr() of a value of the type bytes")]
  public void BeyondTheSubset_IsRefused(string source, string code, string named)
    => Assert.That(PythonSnippet.Refusals(source + "\n\ndef f(n: int) -> int:\n    return n\n"), Has.Some.Contains(code).And.Some.Contains(named).And.None.Contains("PLY0001"));

}
