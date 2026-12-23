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
/// #2064: a generator function of the module as a value, as #2059 makes other functions one: chosen by a
/// condition, kept in a list or a dict, returned, passed, joined over branches; a call through it gives the
/// iterator a direct call gives. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonGeneratorValueTests {

  private static readonly (string Name, string Source, long Argument, string Expected)[] Cases = [
  ("ChosenByACondition_1", "def gen(n: int):\n    for i in range(n):\n        yield i * i\n\n\ndef evens(n: int):\n    yield from range(0, n, 2)\n\n\ndef f(n: int) -> int:\n    g = gen if n > 2 else evens\n    return sum(g(n)) * 10 + len(list(g(n)))\n", 1L, "int 1"),
  ("ChosenByACondition_4", "def gen(n: int):\n    for i in range(n):\n        yield i * i\n\n\ndef evens(n: int):\n    yield from range(0, n, 2)\n\n\ndef f(n: int) -> int:\n    g = gen if n > 2 else evens\n    return sum(g(n)) * 10 + len(list(g(n)))\n", 4L, "int 144"),
  ("KeptInAList_5", "def gen(n: int):\n    for i in range(n):\n        yield i * i\n\n\ndef evens(n: int):\n    yield from range(0, n, 2)\n\n\ndef f(n: int) -> int:\n    makers = [gen, evens]\n    return sum(sum(m(n)) for m in makers)\n", 5L, "int 36"),
  ("KeptInAList_0", "def gen(n: int):\n    for i in range(n):\n        yield i * i\n\n\ndef evens(n: int):\n    yield from range(0, n, 2)\n\n\ndef f(n: int) -> int:\n    makers = [gen, evens]\n    return sum(sum(m(n)) for m in makers)\n", 0L, "int 0"),
  ("KeptInADict_4", "def gen(n: int):\n    for i in range(n):\n        yield i * i\n\n\ndef evens(n: int):\n    yield from range(0, n, 2)\n\n\ndef f(n: int) -> int:\n    table = {'sq': gen, 'ev': evens}\n    return sum(table['sq'](n)) - sum(table['ev'](n))\n", 4L, "int 12"),
  ("Returned_3", "def gen(n: int):\n    for i in range(n):\n        yield i * i\n\n\ndef evens(n: int):\n    yield from range(0, n, 2)\n\n\ndef pick(n: int):\n    if n > 2:\n        return gen\n    return evens\n\n\ndef f(n: int) -> int:\n    return sum(pick(n)(n)) + sum(pick(0)(n))\n", 3L, "int 7"),
  ("Passed_4", "def gen(n: int):\n    for i in range(n):\n        yield i * i\n\n\ndef evens(n: int):\n    yield from range(0, n, 2)\n\n\ndef total(make, n: int) -> int:\n    t = 0\n    for v in make(n):\n        t += v\n    return t\n\n\ndef f(n: int) -> int:\n    return total(gen, n) * 100 + total(evens, n)\n", 4L, "int 1402"),
  ("ABreakLeavesItEarly_5", "def gen(n: int):\n    for i in range(n):\n        yield i * i\n\n\ndef evens(n: int):\n    yield from range(0, n, 2)\n\n\ndef f(n: int) -> int:\n    g = gen if n > 0 else evens\n    t = 0\n    for v in g(n):\n        t += v\n        if v > 3:\n            break\n    return t\n", 5L, "int 5"),
  ("ListedAndJoined_3", "def gen(n: int):\n    for i in range(n):\n        yield i * i\n\n\ndef evens(n: int):\n    yield from range(0, n, 2)\n\n\ndef f(n: int) -> str:\n    g = evens\n    if n > 1:\n        g = gen\n    return ','.join([str(v) for v in g(n)])\n", 3L, "String 0,1,4"),
  ("ListedAndJoined_1", "def gen(n: int):\n    for i in range(n):\n        yield i * i\n\n\ndef evens(n: int):\n    yield from range(0, n, 2)\n\n\ndef f(n: int) -> str:\n    g = evens\n    if n > 1:\n        g = gen\n    return ','.join([str(v) for v in g(n)])\n", 1L, "String 0"),
  // A nested generator function is lifted to the module (#1883), so it is a value as the module's are.
  ("NestedAsAValue_4", "def f(n: int) -> int:\n    def inner(x: int):\n        yield x\n        yield x * 10\n    p = inner\n    return sum(p(n))\n", 4L, "int 44")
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
    var work = Directory.CreateTempSubdirectory("polypiler-generator-values-").FullName;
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

  /// <summary>A coroutine as a value stays refused by name.</summary>
  [TestCase("async def co() -> int:\n    return 1\n\n\ndef f(n: int) -> int:\n    c = co\n    return n\n", "coroutines: #752")]
  public void BeyondTheSubset_IsRefused(string source, string named)
    => Assert.That(PythonSnippet.Refusals(source), Has.Some.Contains("PLY1832").And.Some.Contains(named).And.None.Contains("PLY0001"));

}
