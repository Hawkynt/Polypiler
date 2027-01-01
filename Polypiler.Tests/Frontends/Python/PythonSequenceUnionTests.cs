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
/// #2170, step 1: a name that holds a list of integers at one place and a range at another holds the
/// sequence union of both; <c>len</c>, an index, iteration, <c>in</c> and truth read whichever of the two
/// it is, as CPython reads it. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonSequenceUnionTests {

  private static readonly (string Name, string Source, long Argument, string Expected)[] Cases = [
  ("Parameter", "def g(xs):\n    return len(xs) * 10 + xs[-1]\n\ndef f(n: int) -> int:\n    return g([1, 2]) * 1000 + g(range(n))\n", 5L, "int 22054"),
  ("LocalRebound", "def f(n: int) -> int:\n    xs = [7, 8, 9]\n    if n > 2:\n        xs = range(n)\n    return len(xs) * 10 + xs[0]\n", 4L, "int 40"),
  ("LocalKept", "def f(n: int) -> int:\n    xs = [7, 8, 9]\n    if n > 2:\n        xs = range(n)\n    return len(xs) * 10 + xs[0]\n", 1L, "int 37"),
  ("Iterated", "def g(xs) -> int:\n    t = 0\n    for x in xs:\n        t = t * 10 + x\n    return t\n\ndef f(n: int) -> int:\n    return g([4, 5]) * 10000 + g(range(1, n))\n", 4L, "int 450123"),
  ("Membership", "def g(xs, k: int) -> int:\n    return 1 if k in xs else 0\n\ndef f(n: int) -> int:\n    return g([1, n], n) * 1000 + g([1, 2], n) * 100 + g(range(0, 10, 2), n) * 10 + g(range(0, 10, 3), n)\n", 4L, "int 1010"),
  ("NotIn", "def g(xs, k: int) -> int:\n    return 1 if k not in xs else 0\n\ndef f(n: int) -> int:\n    return g([1], n) * 10 + g(range(n + 1), n)\n", 4L, "int 10"),
  ("Truth", "def g(xs) -> int:\n    return 1 if xs else 0\n\ndef f(n: int) -> int:\n    return g([]) * 1000 + g([n]) * 100 + g(range(n, n)) * 10 + g(range(n))\n", 3L, "int 101"),
  ("NotTruth", "def g(xs) -> int:\n    return 1 if not xs else 0\n\ndef f(n: int) -> int:\n    return g([n]) * 10 + g(range(n, 0))\n", 3L, "int 1"),
  ("Comprehension", "def g(xs) -> int:\n    return sum([x * x for x in xs])\n\ndef f(n: int) -> int:\n    return g([1, 2]) * 1000 + g(range(n))\n", 4L, "int 5014"),
  ("IndexLast", "def g(xs, i: int) -> int:\n    return xs[i]\n\ndef f(n: int) -> int:\n    return g([3, 4, 5], -1) * 100 + g(range(10, 20, 3), n)\n", 2L, "int 516"),
  ("ListIndexError", "def g(xs, i: int) -> int:\n    return xs[i]\n\ndef f(n: int) -> int:\n    return g([3, 4, 5], n) + g(range(n), 0)\n", 3L, "raise IndexError"),
  ("RangeIndexError", "def g(xs, i: int) -> int:\n    return xs[i]\n\ndef f(n: int) -> int:\n    return g([3, 4, 5], 0) + g(range(n), n)\n", 3L, "raise IndexError"),
  ("ListIndexErrorText", "def g(xs, i: int) -> int:\n    return xs[i]\n\ndef f(n: int) -> str:\n    try:\n        return str(g([3], n) + g(range(n), 0))\n    except IndexError as e:\n        return str(e)\n", 3L, "String list index out of range"),
  ("RangeIndexErrorText", "def g(xs, i: int) -> int:\n    return xs[i]\n\ndef f(n: int) -> str:\n    try:\n        return str(g([3], 0) + g(range(n), -n - 1))\n    except IndexError as e:\n        return str(e)\n", 3L, "String range object index out of range"),
  ("EmptyLen", "def g(xs) -> int:\n    return len(xs)\n\ndef f(n: int) -> int:\n    return g([]) * 10 + g(range(n, n))\n", 3L, "int 0"),
  ("Returned", "def g(k: int):\n    if k > 2:\n        return range(k)\n    return [k, k]\n\ndef f(n: int) -> int:\n    a = g(n)\n    b = g(1)\n    return len(a) * 1000 + a[-1] * 100 + len(b) * 10 + b[0]\n", 4L, "int 4321"),
  ("ListAliasSeen", "def g(xs) -> int:\n    return len(xs)\n\ndef f(n: int) -> int:\n    ys = [1]\n    zs = ys\n    zs.append(n)\n    return g(ys) * 10 + g(range(n))\n", 3L, "int 23")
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
    var work = Directory.CreateTempSubdirectory("polypiler-sequence-").FullName;
    try {
      File.WriteAllText(Path.Combine(work, "sequence" + profile.Extension), text);
      File.WriteAllText(Path.Combine(work, "run.mjs"), $"const m = await import(\"./sequence{profile.Extension}\");\nconsole.log(String(m.f({argument}n)));\n");
      var start = new ProcessStartInfo("node", ["run.mjs"]) { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
      using var process = Process.Start(start)!;
      var output = process.StandardOutput.ReadToEnd().TrimEnd('\n', '\r');
      var error = process.StandardError.ReadToEnd();
      process.WaitForExit();
      Assert.That(process.ExitCode, Is.Zero, error + text);
      var shown = (expected.StartsWith("String ", System.StringComparison.Ordinal) ? "String " : "int ") + output;
      Assert.That(shown, Is.EqualTo(expected), text);
    } finally {
      Directory.Delete(work, true);
    }
  }

  /// <summary>What step 1 leaves outside: a write into the union, which a range refuses at run time, and the reads of later steps.</summary>
  [TestCase("    xs.append(1)\n    return len(xs)\n", "sequence operation 'append' of a value of the type list[int] | range")]
  [TestCase("    xs[0] = 1\n    return len(xs)\n", "assignment to an element of a value of the type list[int] | range")]
  [TestCase("    return len(xs[1:])\n", "of a value of the type list[int] | range is not supported")]
  [TestCase("    return 1 if 2.0 in xs else 0\n", "sequence operation 'in of the types float and list[int] | range'")]
  public void FormsOutsideTheStep_AreRefused(string body, string diagnostic)
    => Assert.That(PythonSnippet.Refusals("def g(xs) -> int:\n" + body + "\ndef f(n: int) -> int:\n    return g([1, 2]) + g(range(n))\n"), Has.Some.Contains(diagnostic));

  /// <summary>A union needs one element type, and a declared list[int] stays a contract that takes no range.</summary>
  [TestCase("def g(xs):\n    return len(xs)\n\ndef f(n: int) -> int:\n    return g(['a']) * 10 + g(range(n))\n", "'g.xs' holds values of the types list[str] and range")]
  [TestCase("def g(xs: list[int]) -> int:\n    return len(xs)\n\ndef f(n: int) -> int:\n    return g(range(n))\n", "'g(range(n))' gives a value of the type range where one of the type list[int] is held")]
  public void SequencesWithoutOneUnion_AreRefused(string source, string diagnostic)
    => Assert.That(PythonSnippet.Refusals(source), Has.Some.Contains(diagnostic));

}
