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
/// #2135: <c>sep.join</c> of any iterable of <c>str</c> - a generator expression, a generator, <c>map</c>,
/// <c>filter</c>, <c>iter</c>, <c>reversed</c> and a <c>str</c> - collects the iterable first, as CPython's
/// <c>PySequence_Fast</c> does, then joins it. An element of a variant that holds no <c>str</c> raises
/// CPython's <c>TypeError</c>. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonJoinIterableTests {

  private static readonly (string Name, string Source, string Expected)[] Cases = [
  ("AGeneratorExpression", "def f(n: int) -> str:\n    return ','.join(str(v) for v in range(n + 2))\n",
    "String 0,1,2"),
  ("AMap", "def f(n: int) -> str:\n    return ''.join(map(str, [n, 2]))\n",
    "String 12"),
  ("AFilter", "def f(n: int) -> str:\n    return '-'.join(filter(lambda s: s != 'b', ['a', 'b', 'c' * n]))\n",
    "String a-c"),
  ("AnIter", "def f(n: int) -> str:\n    return ','.join(iter(['a', 'b' * n]))\n",
    "String a,b"),
  ("AGeneratorFunction", "def words(n: int):\n    for i in range(n + 1):\n        yield 'w' + str(i)\n\n\ndef f(n: int) -> str:\n    return '+'.join(words(n))\n",
    "String w0+w1"),
  ("AnEmptyIterator", "def f(n: int) -> str:\n    return '[' + ','.join(str(v) for v in range(n - 1)) + ']'\n",
    "String []"),
  ("OneElement", "def f(n: int) -> str:\n    return ','.join(str(v) for v in range(n))\n",
    "String 0"),
  ("AReversed", "def f(n: int) -> str:\n    return ','.join(reversed(['a', 'b' * n]))\n",
    "String b,a"),
  ("AString", "def f(n: int) -> str:\n    return ','.join('ab' * n)\n",
    "String a,b"),
  ("ASortedLeftAlone", "def f(n: int) -> str:\n    return ','.join(sorted(['b', 'a' * n]))\n",
    "String a,b"),
  ("ATupleDisplay", "def f(n: int) -> str:\n    return '-'.join(('x', 'y' * n))\n",
    "String x-y"),
  ("AVariantOfStr", "def k(v) -> str:\n    return ','.join(x for x in [v, v])\n\n\ndef f(n: int) -> str:\n    return k('z') + (k(n) if n < 0 else '')\n",
    "String z,z"),
  ("AVariantHoldingAnInt_RaisesTypeError", "def k(v) -> str:\n    return ','.join(x for x in [v, v])\n\n\ndef f(n: int) -> str:\n    try:\n        return k('z') + k(n)\n    except TypeError as e:\n        return str(e)\n",
    "String sequence item 0: expected str instance, int found"),
  ("ASecondVariantHoldingAFloat_RaisesTypeError", "def k(a, b) -> str:\n    return ','.join(x for x in [a, b])\n\n\ndef f(n: int) -> str:\n    try:\n        return k('z', 'y') + (k(n, 'q') if n < 0 else '') + k('a', 2.5)\n    except TypeError as e:\n        return str(e)\n",
    "String sequence item 1: expected str instance, float found")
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
    var work = Directory.CreateTempSubdirectory("polypiler-join-").FullName;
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

  /// <summary>An iterable of something that is never a <c>str</c> stays refused by name.</summary>
  [TestCase("def g(n: int) -> str:\n    return ','.join(range(n))\n", "PLY1802", "join() of a value of the type")]
  [TestCase("def g(n: int) -> str:\n    return ','.join(v for v in [n])\n", "PLY1802", "join() of a value of the type")]
  public void BeyondTheSubset_IsRefused(string source, string code, string named)
    => Assert.That(PythonSnippet.Refusals(source + "\n\ndef f(n: int) -> int:\n    return n\n"), Has.Some.Contains(code).And.Some.Contains(named).And.None.Contains("PLY0001"));

}
