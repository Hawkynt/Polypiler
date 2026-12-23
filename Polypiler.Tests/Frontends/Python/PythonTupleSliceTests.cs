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
/// #780: a slice of a tuple with constant bounds, a new tuple of the items at the positions
/// <c>slice.indices</c> gives for its known length. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonTupleSliceTests {

  private static readonly (string Name, string Source, long Argument, string Expected)[] Cases = [
  ("Tail", "def f(n: int) -> int:\n    t = (n, 2, 3, 4)\n    a, b, c = t[1:]\n    return a * 100 + b * 10 + c\n", 1L, "int 234"),
  ("Head", "def f(n: int) -> int:\n    t = (n, 2, 3, 4)\n    a, b = t[:2]\n    return a * 10 + b\n", 1L, "int 12"),
  ("Reversed", "def f(n: int) -> int:\n    t = (n, 2, 3)\n    a, b, c = t[::-1]\n    return a * 100 + b * 10 + c\n", 1L, "int 321"),
  ("FromTheEnd", "def f(n: int) -> int:\n    t = (1, 2, 3, n)\n    a, b = t[-2:]\n    return a * 10 + b\n", 4L, "int 34"),
  ("EveryOther", "def f(n: int) -> int:\n    t = (n, 2, 3, 4, 5)\n    a, b, c = t[::2]\n    return a * 100 + b * 10 + c\n", 1L, "int 135"),
  ("NegativeStepBounds", "def f(n: int) -> int:\n    t = (0, 1, 2, 3, 4, n)\n    a, b = t[-1:1:-3]\n    return a * 10 + b\n", 5L, "int 52"),
  ("ClampedOutside", "def f(n: int) -> int:\n    t = (n, 2)\n    a, b = t[-100:100]\n    return a * 10 + b\n", 1L, "int 12"),
  ("Empty", "def f(n: int) -> int:\n    t = (n, 2, 3)\n    return len(t[2:1])\n", 1L, "int 0"),
  ("EmptyOfTheTail", "def f(n: int) -> int:\n    t = (n,)\n    return len(t[1:])\n", 1L, "int 0"),
  ("OneItem", "def f(n: int) -> int:\n    t = (n, 2, 3)\n    return t[1:2][0]\n", 1L, "int 2"),
  ("WholeCopy", "def f(n: int) -> int:\n    t = (n, 2, 3)\n    return 1 if t[:] == t else 0\n", 1L, "int 1"),
  ("Mixed", "def f(n: int) -> str:\n    t = (n, 2.5, True)\n    a, b = t[1:]\n    return str(b) + str(a)\n", 1L, "String True2.5"),
  ("SliceOfASlice", "def f(n: int) -> int:\n    t = (1, 2, 3, 4, 5, n)\n    a, b = t[1:][::3]\n    return a * 10 + b\n", 6L, "int 25"),
  ("Summed", "def f(n: int) -> int:\n    t = (n, 20, 30, 40)\n    return sum(t[1:3])\n", 1L, "int 50"),
  ("Equality", "def f(n: int) -> int:\n    t = (n, 2, 3)\n    return 1 if t[1:] == (2, 3) else 0\n", 1L, "int 1"),
  ("Returned", "def g(n: int) -> tuple[int, int]:\n    t = (n, n + 1, n + 2)\n    return t[1:]\n\ndef f(n: int) -> int:\n    a, b = g(n)\n    return a * 10 + b\n", 1L, "int 23"),
  ("StepZero", "def f(n: int) -> int:\n    t = (n, 2, 3)\n    u = t[::0]\n    return 0\n", 1L, "raise ValueError"),
  ("StepZeroCaught", "def f(n: int) -> str:\n    t = (n, 2, 3)\n    try:\n        u = t[::0]\n        return 'no'\n    except ValueError as e:\n        return str(e)\n", 1L, "String slice step cannot be zero"),
  ("StepZeroAfterABound", "def f(n: int) -> str:\n    t = (n, 2, 3)\n    try:\n        u = t[n:5:0]\n        return 'no'\n    except ValueError as e:\n        return str(e) + '!'\n", 1L, "String slice step cannot be zero!"),
  ("NoneBounds", "def f(n: int) -> int:\n    t = (n, 2, 3)\n    a, b, c = t[None:None:-1]\n    return a * 100 + b * 10 + c\n", 1L, "int 321")
  ];

  private static IEnumerable<TestCaseData> Named(string method, bool raising = true)
    => Cases.Where(item => raising || !item.Expected.StartsWith("raise ", System.StringComparison.Ordinal)).Select(item => new TestCaseData(item.Source, item.Argument, item.Expected).SetName($"{method}({item.Name})"));

  private static IEnumerable<TestCaseData> Interpreted() => Named(nameof(TheInterpreter_RunsAsCPython));

  private static IEnumerable<TestCaseData> CSharp() => Named(nameof(TheEmittedCSharp_RunsAsCPython));

  private static IEnumerable<TestCaseData> JavaScript() => Named(nameof(TheEmittedJavaScript_OnNode_RunsAsCPython), false);

  [TestCaseSource(nameof(Interpreted))]
  public void TheInterpreter_RunsAsCPython(string source, long argument, string expected)
    => Assert.That(PythonSnippet.Run(source, "f", argument), Is.EqualTo(expected));

  [TestCaseSource(nameof(CSharp)), Category("Slow")]
  public void TheEmittedCSharp_RunsAsCPython(string source, long argument, string expected) {
    var build = GeneratedCSharp.Compile(LegalizedCSharp.Emit(PythonSnippet.Module(source)).Single().Content, false);
    Assert.That(PythonOutcome.Invoked(build.Method("f"), new PythonCall("f", [argument])), Is.EqualTo(expected));
  }

  /// <summary>Node runs the cases that return; the errors are the interpreter's and the C# compiler's to show, their texts every backend's.</summary>
  [TestCaseSource(nameof(JavaScript)), Category("EndToEnd")]
  public void TheEmittedJavaScript_OnNode_RunsAsCPython(string source, long argument, string expected) {
    var profile = JavaScriptProfile.Parse("es2022", "esm");
    var text = LegalizedJavaScript.Emit(PythonSnippet.Module(source), profile).Single().Content;
    var work = Directory.CreateTempSubdirectory("polypiler-tuple-slice-").FullName;
    try {
      File.WriteAllText(Path.Combine(work, "slice" + profile.Extension), text);
      File.WriteAllText(Path.Combine(work, "run.mjs"), $"const m = await import(\"./slice{profile.Extension}\");\nconsole.log(String(m.f({argument}n)));\n");
      var start = new ProcessStartInfo("node", ["run.mjs"]) { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
      using var process = Process.Start(start)!;
      var output = process.StandardOutput.ReadToEnd().TrimEnd('\n', '\r');
      var error = process.StandardError.ReadToEnd();
      process.WaitForExit();
      Assert.That(process.ExitCode, Is.Zero, error + text);
      var shown = expected.StartsWith("bool ", System.StringComparison.Ordinal) ? "bool " + (output == "true" ? "True" : "False")
        : (expected.StartsWith("String ", System.StringComparison.Ordinal) ? "String " : "int ") + output;
      Assert.That(shown, Is.EqualTo(expected), text);
    } finally {
      Directory.Delete(work, true);
    }
  }

  /// <summary>A slice of a tuple of items of several types whose bounds are not constants, refused by name; one of a single item type is a tuple of any length (PythonTupleOfAnyLengthTests).</summary>
  [TestCase("    t = (n, 2.5, 3)\n    return len(t[n:])\n", "slice form 't[n:]' of a tuple of the types int, float, int is not supported: its bounds are not known at compile time")]
  [TestCase("    t = (n, 2.5, 3)\n    return len(t[::n])\n", "slice form 't[::n]' of a tuple of the types int, float, int is not supported: its bounds are not known at compile time")]
  [TestCase("    t = (n, 2.5, 3)\n    return len(t[:True])\n", "its bounds are not known at compile time")]
  public void FormsOutsideTheSubset_AreRefused(string body, string diagnostic)
    => Assert.That(PythonSnippet.Refusals("def f(n: int) -> int:\n" + body), Has.Some.Contains(diagnostic));

  /// <summary>The tuple is evaluated once, before its items are taken, and also where none is.</summary>
  [TestCase("def g(log: list[int], n: int) -> tuple[int, int, int]:\n    log.append(n)\n    return (n, n + 1, n + 2)\n\ndef f(n: int) -> int:\n    log: list[int] = []\n    a, b = g(log, n)[1:]\n    c = len(g(log, n)[3:])\n    return len(log) * 100 + a * 10 + b + c\n", 1L, "int 223")]
  public void TheTuple_IsEvaluatedOnce(string source, long argument, string expected)
    => Assert.That(PythonSnippet.Run(source, "f", argument), Is.EqualTo(expected));

}
