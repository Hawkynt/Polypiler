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
/// #2139: a list of an optional <c>bool</c>, <c>int</c>, <c>float</c> or <c>str</c>, hinted or inferred from a
/// display, holds its items as variants (ADR 0300) - no collection of the IR holds an optional - and reads,
/// writes, iterates and tests them as CPython does. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonListOfOptionalsTests {

  private static readonly (string Name, string Source, string Expected)[] Cases = [
  ("AHintedListOfOptionalInts", "def f(n: int) -> str:\n    xs: list[int | None] = [n, None]\n    return str(len(xs)) + str(xs[1] is None) + str(xs[0])\n",
    "String 2True1"),
  ("TheOptionalSpelling", "from typing import Optional\n\n\ndef f(n: int) -> str:\n    xs: list[Optional[float]] = [None, n / 2]\n    return str(xs[0] is None) + str(xs[1])\n",
    "String True0.5"),
  ("AnInferredDisplay", "def f(n: int) -> str:\n    xs = [n, None, n + 1]\n    return str(xs[2]) + str(xs[1] is not None)\n",
    "String 2False"),
  ("Appended", "def f(n: int) -> str:\n    xs: list[int | None] = []\n    xs.append(None)\n    xs.append(n)\n    return str(xs[0]) + str(xs[1]) + str(len(xs))\n",
    "String None12"),
  ("Iterated", "def f(n: int) -> str:\n    xs: list[int | None] = [n, None, 3]\n    total = 0\n    for x in xs:\n        if x is not None:\n            total += x\n    return str(total)\n",
    "String 4"),
  ("Strs", "def f(n: int) -> str:\n    xs = ['a' * n, None]\n    return repr(xs[0]) + str(xs[1] is None)\n",
    "String 'a'True"),
  ("Bools", "def f(n: int) -> str:\n    xs: list[bool | None] = [n > 0, None]\n    return str(xs[0]) + str(xs[1])\n",
    "String TrueNone"),
  ("AllNone", "def f(n: int) -> str:\n    xs: list[int | None] = [None, None]\n    return str(xs[0] is None and xs[1] is None)\n",
    "String True"),
  ("NoNone", "def f(n: int) -> str:\n    xs: list[int | None] = [n, n]\n    return str(xs[0] + xs[1])\n",
    "String 2"),
  ("Empty", "def f(n: int) -> str:\n    xs: list[int | None] = []\n    return str(len(xs))\n",
    "String 0"),
  ("Assigned", "def f(n: int) -> str:\n    xs: list[int | None] = [n, n]\n    xs[0] = None\n    return str(xs[0]) + str(xs[1])\n",
    "String None1"),
  ("ReadBackIntoAnOptional", "def g(xs: list[int | None]) -> int | None:\n    return xs[0]\n\n\ndef f(n: int) -> str:\n    xs: list[int | None] = [n]\n    ys: list[int | None] = [None]\n    y = g(xs)\n    return str(y is None) + str(g(ys))\n",
    "String FalseNone"),
  ("ANoneUsedAsAnInt_RaisesTypeError", "def f(n: int) -> str:\n    xs: list[int | None] = [None]\n    try:\n        return str(xs[0] + n)\n    except TypeError as e:\n        return str(e)\n",
    "String unsupported operand type(s) for +: 'NoneType' and 'int'")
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
    var work = Directory.CreateTempSubdirectory("polypiler-listopt-").FullName;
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

  /// <summary>A list of an optional that no variant holds, an optional tuple, is refused by name rather than given to the IR ill-typed.</summary>
  [TestCase("def g(n: int) -> int:\n    xs = [(n, n), None]\n    return len(xs)\n", "PLY1820", "a list of tuple[int, int] | None")]
  public void BeyondTheSubset_IsRefused(string source, string code, string named)
    => Assert.That(PythonSnippet.Refusals(source + "\n\ndef f(n: int) -> int:\n    return n\n"), Has.Some.Contains(code).And.Some.Contains(named).And.None.Contains("PLY0100").And.None.Contains("PLY0001"));

}
