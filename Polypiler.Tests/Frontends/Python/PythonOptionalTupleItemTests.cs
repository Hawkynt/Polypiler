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
/// #1972: a tuple holds a number or a truth value that may be None, as an item of a struct the IR verifies; None equals only None and a number compares by value. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonOptionalTupleItemTests {

  private static readonly (string Name, string Source, long Argument, string Expected)[] Cases = [
  ("MixedItemsHoldNone", "def pick(n: int) -> int | None:\n    if n > 2:\n        return n\n    return None\n\n\ndef show(t: tuple[int, int | None]) -> str:\n    a, b = t\n    return str(a) + ':' + str(b)\n\n\ndef f(n: int) -> str:\n    x = pick(n)\n    t = (n, x)\n    u = (pick(1), n)\n    flags = (n > 1, True if n > 5 else None)\n    same = t == (n, pick(n))\n    return show(t) + ' ' + str(u[0]) + ' ' + str(u[1]) + ' ' + str(same) + ' ' + str(t[1] is None) + ' ' + str(flags[1])\n", 1L, "String 1:None None 1 True True None"),
  ("MixedItemsHoldValues", "def pick(n: int) -> int | None:\n    if n > 2:\n        return n\n    return None\n\n\ndef show(t: tuple[int, int | None]) -> str:\n    a, b = t\n    return str(a) + ':' + str(b)\n\n\ndef f(n: int) -> str:\n    x = pick(n)\n    t = (n, x)\n    u = (pick(1), n)\n    flags = (n > 1, True if n > 5 else None)\n    same = t == (n, pick(n))\n    return show(t) + ' ' + str(u[0]) + ' ' + str(u[1]) + ' ' + str(same) + ' ' + str(t[1] is None) + ' ' + str(flags[1])\n", 3L, "String 3:3 None 3 True False None"),
  ("MixedItemsHoldBoth", "def pick(n: int) -> int | None:\n    if n > 2:\n        return n\n    return None\n\n\ndef show(t: tuple[int, int | None]) -> str:\n    a, b = t\n    return str(a) + ':' + str(b)\n\n\ndef f(n: int) -> str:\n    x = pick(n)\n    t = (n, x)\n    u = (pick(1), n)\n    flags = (n > 1, True if n > 5 else None)\n    same = t == (n, pick(n))\n    return show(t) + ' ' + str(u[0]) + ' ' + str(u[1]) + ' ' + str(same) + ' ' + str(t[1] is None) + ' ' + str(flags[1])\n", 6L, "String 6:6 None 6 True False True"),
  ("EqualityBothNone", "def pick(n: int) -> int | None:\n    if n > 2:\n        return n\n    return None\n\n\ndef f(n: int) -> str:\n    a = (pick(n), 1)\n    b = (pick(n + 1), 1)\n    c = (pick(n), 1)\n    return str(a == b) + ' ' + str(a == c) + ' ' + str(a != b)\n", 1L, "String True True False"),
  ("EqualityNoneAndValue", "def pick(n: int) -> int | None:\n    if n > 2:\n        return n\n    return None\n\n\ndef f(n: int) -> str:\n    a = (pick(n), 1)\n    b = (pick(n + 1), 1)\n    c = (pick(n), 1)\n    return str(a == b) + ' ' + str(a == c) + ' ' + str(a != b)\n", 2L, "String False True True"),
  ("EqualityBothValues", "def pick(n: int) -> int | None:\n    if n > 2:\n        return n\n    return None\n\n\ndef f(n: int) -> str:\n    a = (pick(n), 1)\n    b = (pick(n + 1), 1)\n    c = (pick(n), 1)\n    return str(a == b) + ' ' + str(a == c) + ' ' + str(a != b)\n", 3L, "String False True True"),
  ("OptionalBoolNone", "def flag(n: int) -> bool | None:\n    if n == 0:\n        return None\n    return n > 1\n\n\ndef f(n: int) -> str:\n    t = (flag(n), n)\n    if t[0] is None:\n        return 'none'\n    return 'yes' if t[0] else 'no'\n", 0L, "String none"),
  ("OptionalBoolFalse", "def flag(n: int) -> bool | None:\n    if n == 0:\n        return None\n    return n > 1\n\n\ndef f(n: int) -> str:\n    t = (flag(n), n)\n    if t[0] is None:\n        return 'none'\n    return 'yes' if t[0] else 'no'\n", 1L, "String no"),
  ("OptionalBoolTrue", "def flag(n: int) -> bool | None:\n    if n == 0:\n        return None\n    return n > 1\n\n\ndef f(n: int) -> str:\n    t = (flag(n), n)\n    if t[0] is None:\n        return 'none'\n    return 'yes' if t[0] else 'no'\n", 2L, "String yes"),
  ("OptionalFloatNone", "def half(n: int) -> float | None:\n    if n < 0:\n        return None\n    return 2.5 if n > 2 else 0.5\n\n\ndef f(n: int) -> str:\n    t = (n, half(n))\n    v = t[1]\n    if v is None:\n        return 'none'\n    return str(v > 1)\n", -1L, "String none"),
  ("OptionalFloatSmall", "def half(n: int) -> float | None:\n    if n < 0:\n        return None\n    return 2.5 if n > 2 else 0.5\n\n\ndef f(n: int) -> str:\n    t = (n, half(n))\n    v = t[1]\n    if v is None:\n        return 'none'\n    return str(v > 1)\n", 1L, "String False"),
  ("OptionalFloatLarge", "def half(n: int) -> float | None:\n    if n < 0:\n        return None\n    return 2.5 if n > 2 else 0.5\n\n\ndef f(n: int) -> str:\n    t = (n, half(n))\n    v = t[1]\n    if v is None:\n        return 'none'\n    return str(v > 1)\n", 4L, "String True"),
  ("ReturnedPairBothNone", "def pick(n: int) -> int | None:\n    if n > 2:\n        return n\n    return None\n\n\ndef pair(n: int) -> tuple[int | None, int | None]:\n    return (pick(n), pick(n - 1))\n\n\ndef f(n: int) -> int:\n    a, b = pair(n)\n    return (0 if a is None else a) * 10 + (0 if b is None else b)\n", 2L, "int 0"),
  ("ReturnedPairFirstOnly", "def pick(n: int) -> int | None:\n    if n > 2:\n        return n\n    return None\n\n\ndef pair(n: int) -> tuple[int | None, int | None]:\n    return (pick(n), pick(n - 1))\n\n\ndef f(n: int) -> int:\n    a, b = pair(n)\n    return (0 if a is None else a) * 10 + (0 if b is None else b)\n", 3L, "int 30"),
  ("ReturnedPairBoth", "def pick(n: int) -> int | None:\n    if n > 2:\n        return n\n    return None\n\n\ndef pair(n: int) -> tuple[int | None, int | None]:\n    return (pick(n), pick(n - 1))\n\n\ndef f(n: int) -> int:\n    a, b = pair(n)\n    return (0 if a is None else a) * 10 + (0 if b is None else b)\n", 5L, "int 54")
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
    var work = Directory.CreateTempSubdirectory("polypiler-optional-tuple-").FullName;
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
