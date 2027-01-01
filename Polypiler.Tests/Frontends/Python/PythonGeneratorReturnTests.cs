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
/// #1973: a bare return ends a generator without adding None to what it yields, wherever it stands: before the first yield, in a loop that never ends, in a branch after a yield. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonGeneratorReturnTests {

  private static readonly (string Name, string Source, long Argument, string Expected)[] Cases = [
  ("ReturnBeforeTheFirstYieldTaken", "def gen(n: int):\n    if n < 0:\n        return\n    for i in range(n):\n        yield i * 2\n\n\ndef f(n: int) -> int:\n    return sum(gen(n)) + len(list(gen(n)))\n", -1L, "int 0"),
  ("ReturnBeforeTheFirstYieldSkipped", "def gen(n: int):\n    if n < 0:\n        return\n    for i in range(n):\n        yield i * 2\n\n\ndef f(n: int) -> int:\n    return sum(gen(n)) + len(list(gen(n)))\n", 3L, "int 9"),
  ("ReturnInAnEndlessLoopAtOnce", "def gen(n: int):\n    i = 0\n    while True:\n        if i >= n:\n            return\n        yield i\n        i += 1\n\n\ndef f(n: int) -> int:\n    total = 0\n    for v in gen(n):\n        total = total * 10 + v\n    return total\n", 0L, "int 0"),
  ("ReturnInAnEndlessLoopLater", "def gen(n: int):\n    i = 0\n    while True:\n        if i >= n:\n            return\n        yield i\n        i += 1\n\n\ndef f(n: int) -> int:\n    total = 0\n    for v in gen(n):\n        total = total * 10 + v\n    return total\n", 4L, "int 123"),
  ("ReturnAfterAYieldEarly", "def gen(n: int):\n    for i in range(10):\n        yield 'x' + str(i)\n        if i == n:\n            return\n\n\ndef f(n: int) -> str:\n    return ','.join(list(gen(n)))\n", 0L, "String x0"),
  ("ReturnAfterAYieldLate", "def gen(n: int):\n    for i in range(10):\n        yield 'x' + str(i)\n        if i == n:\n            return\n\n\ndef f(n: int) -> str:\n    return ','.join(list(gen(n)))\n", 3L, "String x0,x1,x2,x3"),
  ("ReturnAfterAYieldNever", "def gen(n: int):\n    for i in range(10):\n        yield 'x' + str(i)\n        if i == n:\n            return\n\n\ndef f(n: int) -> str:\n    return ','.join(list(gen(n)))\n", 12L, "String x0,x1,x2,x3,x4,x5,x6,x7,x8,x9"),
  ("HintedReturnTaken", "from typing import Iterator\n\n\ndef gen(n: int) -> Iterator[int]:\n    if n == 0:\n        return\n    yield n\n    yield n + 1\n\n\ndef f(n: int) -> int:\n    return sum(gen(n))\n", 0L, "int 0"),
  ("HintedReturnSkipped", "from typing import Iterator\n\n\ndef gen(n: int) -> Iterator[int]:\n    if n == 0:\n        return\n    yield n\n    yield n + 1\n\n\ndef f(n: int) -> int:\n    return sum(gen(n))\n", 5L, "int 11"),
  ("ReturnBeforeAYieldOfAMatchTaken", "def gen(n: int):\n    for i in range(n):\n        if i == 3:\n            return\n        match i % 2:\n            case 0:\n                yield i\n            case _:\n                yield -i\n\n\ndef f(n: int) -> int:\n    total = 0\n    for v in gen(n):\n        total = total * 10 + v\n    return total\n", 6L, "int -8"),
  ("ReturnBeforeAYieldOfAMatchSkipped", "def gen(n: int):\n    for i in range(n):\n        if i == 3:\n            return\n        match i % 2:\n            case 0:\n                yield i\n            case _:\n                yield -i\n\n\ndef f(n: int) -> int:\n    total = 0\n    for v in gen(n):\n        total = total * 10 + v\n    return total\n", 2L, "int -1")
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
    var work = Directory.CreateTempSubdirectory("polypiler-generator-return-").FullName;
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
