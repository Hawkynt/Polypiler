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
/// #780: a range as a value - held, passed, returned - with <c>len</c>, an index, a slice and <c>in</c>
/// computed from its start, stop and step as CPython's <c>rangeobject.c</c> computes them, exact at any
/// size. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonRangeValueTests {

  private static readonly (string Name, string Source, long Argument, string Expected)[] Cases = [
  ("LenOfAStep", "def f(n: int) -> int:\n    r = range(0, n, 3)\n    return len(r)\n", 10L, "int 4"),
  ("LenEmpty", "def f(n: int) -> int:\n    return len(range(n, 0))\n", 5L, "int 0"),
  ("LenNegativeStep", "def f(n: int) -> int:\n    return len(range(n, -n, -4))\n", 9L, "int 5"),
  ("LenNotEvenlyDivided", "def f(n: int) -> int:\n    return len(range(1, n, 2))\n", 8L, "int 4"),
  ("LenOverSysMaxsize", "def f(n: int) -> int:\n    r = range(-n, 2 ** 63)\n    return len(r)\n", 1L, "raise OverflowError"),
  ("LenOfMaxsizeItself", "def f(n: int) -> int:\n    return len(range(n, 2 ** 63 - 1 + n))\n", 0L, "int 9223372036854775807"),
  ("LenOfHugeStepped", "def f(n: int) -> int:\n    return len(range(0, 2 ** 100, 2 ** 40)) + n\n", 1L, "int 1152921504606846977"),
  ("IndexFirst", "def f(n: int) -> int:\n    r = range(5, 50, n)\n    return r[0]\n", 7L, "int 5"),
  ("IndexLast", "def f(n: int) -> int:\n    r = range(5, 50, n)\n    return r[-1]\n", 7L, "int 47"),
  ("IndexInside", "def f(n: int) -> int:\n    r = range(5, 50, n)\n    return r[2]\n", 7L, "int 19"),
  ("IndexNegativeStep", "def f(n: int) -> int:\n    r = range(n, 0, -3)\n    return r[1] * 100 + r[-1]\n", 20L, "int 1702"),
  ("IndexJustOutside", "def f(n: int) -> int:\n    r = range(n)\n    return r[n]\n", 4L, "raise IndexError"),
  ("IndexJustOutsideNegative", "def f(n: int) -> int:\n    r = range(n)\n    return r[-n - 1]\n", 4L, "raise IndexError"),
  ("IndexOnTheNegativeEdge", "def f(n: int) -> int:\n    r = range(n)\n    return r[-n]\n", 4L, "int 0"),
  ("IndexOfEmpty", "def f(n: int) -> int:\n    return range(n, n)[0]\n", 4L, "raise IndexError"),
  ("IndexErrorText", "def f(n: int) -> str:\n    try:\n        return str(range(n)[n])\n    except IndexError as e:\n        return str(e)\n", 3L, "String range object index out of range"),
  ("IndexOfBool", "def f(n: int) -> int:\n    r = range(n, 20)\n    return r[True]\n", 3L, "int 4"),
  ("IndexHuge", "def f(n: int) -> int:\n    r = range(0, 2 ** 80, 2 ** 70)\n    return r[n] // 2 ** 70\n", 3L, "int 3"),
  ("InTheRange", "def f(n: int) -> int:\n    r = range(1, 20, 3)\n    return 1 if n in r else 0\n", 7L, "int 1"),
  ("OffTheStep", "def f(n: int) -> int:\n    r = range(1, 20, 3)\n    return 1 if n in r else 0\n", 8L, "int 0"),
  ("AtTheStop", "def f(n: int) -> int:\n    r = range(1, 19, 3)\n    return 1 if n in r else 0\n", 19L, "int 0"),
  ("BeforeTheStart", "def f(n: int) -> int:\n    r = range(1, 20, 3)\n    return 1 if n in r else 0\n", -2L, "int 0"),
  ("InADescending", "def f(n: int) -> int:\n    r = range(20, 1, -3)\n    return (1 if n in r else 0) * 10 + (1 if n + 1 in r else 0)\n", 14L, "int 10"),
  ("AtTheStopDescending", "def f(n: int) -> int:\n    r = range(20, 2, -3)\n    return 1 if n in r else 0\n", 2L, "int 0"),
  ("NotInEmpty", "def f(n: int) -> int:\n    return 1 if n in range(n, n) else 0\n", 3L, "int 0"),
  ("NotIn", "def f(n: int) -> int:\n    return 1 if n not in range(0, 10, 2) else 0\n", 3L, "int 1"),
  ("BoolIn", "def f(n: int) -> int:\n    return 1 if True in range(n) else 0\n", 2L, "int 1"),
  ("SliceStep", "def f(n: int) -> int:\n    s = range(n)[1::2]\n    return len(s) * 1000 + s[0] * 100 + s[-1]\n", 10L, "int 5109"),
  ("SliceBounds", "def f(n: int) -> int:\n    s = range(3, 40, 4)[2:-2]\n    return len(s) * 10000 + s[0] * 100 + s[-1] + n\n", 0L, "int 61131"),
  ("SliceReversed", "def f(n: int) -> int:\n    s = range(n)[::-1]\n    return s[0] * 100 + s[-1] * 10 + len(s)\n", 6L, "int 506"),
  ("SliceNegativeStepBounds", "def f(n: int) -> int:\n    s = range(0, 30, 3)[-2:1:-3]\n    return s[0] * 1000 + s[-1] * 10 + len(s) + n\n", 0L, "int 24063"),
  ("SliceOutsideClamped", "def f(n: int) -> int:\n    s = range(n)[-100:100]\n    return len(s)\n", 5L, "int 5"),
  ("SliceEmpty", "def f(n: int) -> int:\n    s = range(n)[4:2]\n    return len(s)\n", 6L, "int 0"),
  ("SliceOfSlice", "def f(n: int) -> int:\n    s = range(100)[10:90:n][1::2]\n    return s[0] * 1000 + s[-1] + len(s) * 100000\n", 3L, "int 1313085"),
  ("SliceIterated", "def f(n: int) -> int:\n    t = 0\n    for x in range(n)[::3]:\n        t = t * 10 + x\n    return t\n", 10L, "int 369"),
  ("SliceStepZero", "def f(n: int) -> int:\n    return len(range(n)[::0])\n", 3L, "raise ValueError"),
  ("SliceStepZeroText", "def f(n: int) -> str:\n    try:\n        return str(len(range(n)[::n - n]))\n    except ValueError as e:\n        return str(e)\n", 3L, "String slice step cannot be zero"),
  ("HeldTwice", "def f(n: int) -> int:\n    r = range(n, 0, -1)\n    a = sum(r)\n    b = 0\n    for x in r:\n        b = b * 10 + x\n    return a * 100000 + b\n", 4L, "int 1004321"),
  ("ListOfHeld", "def f(n: int) -> int:\n    r = range(1, n)\n    xs = list(r)\n    return len(xs) * 100 + xs[-1] + sum(r)\n", 5L, "int 414"),
  ("Parameter", "def g(r: range) -> int:\n    return len(r) * 100 + r[-1]\n\ndef f(n: int) -> int:\n    return g(range(1, n, 2))\n", 9L, "int 407"),
  ("Returned", "def g(k: int) -> range:\n    return range(k, 0, -2)\n\ndef f(n: int) -> int:\n    r = g(n)\n    return len(r) * 100 + r[1]\n", 9L, "int 507"),
  ("StepZero", "def f(n: int) -> int:\n    r = range(0, 5, n)\n    return len(r)\n", 0L, "raise ValueError"),
  ("StepZeroText", "def f(n: int) -> str:\n    try:\n        return str(len(range(0, 5, n)))\n    except ValueError as e:\n        return str(e)\n", 0L, "String range() arg 3 must not be zero"),
  ("LenOverText", "def f(n: int) -> str:\n    try:\n        return str(len(range(-n, 2 ** 63)))\n    except OverflowError as e:\n        return str(e)\n", 1L, "String Python int too large to convert to C ssize_t"),
  ("Comprehension", "def f(n: int) -> int:\n    r = range(n)\n    return sum([x * x for x in r if x in r[1::2]])\n", 6L, "int 35"),
  ("Str", "def f(n: int) -> str:\n    return str(range(n))\n", 3L, "String range(0, 3)"),
  ("StrWithAStep", "def f(n: int) -> str:\n    return str(range(0, 10, n))\n", 2L, "String range(0, 10, 2)"),
  ("StrOfStepOne", "def f(n: int) -> str:\n    return str(range(1, 5, n))\n", 1L, "String range(1, 5)"),
  ("Repr", "def f(n: int) -> str:\n    r = range(-n, n, 3)\n    return repr(r)\n", 4L, "String range(-4, 4, 3)"),
  ("FString", "def f(n: int) -> str:\n    r = range(n, 0, -1)\n    return f'{r}!'\n", 3L, "String range(3, 0, -1)!"),
  ("StrOfASlice", "def f(n: int) -> str:\n    return str(range(n)[1::2])\n", 10L, "String range(1, 10, 2)"),
  ("ListOfIt", "def f(n: int) -> int:\n    xs = list(range(n, 0, -2))\n    return len(xs) * 1000 + xs[0] * 10 + xs[-1]\n", 9L, "int 5091"),
  ("SumOfIt", "def f(n: int) -> int:\n    r = range(1, n)\n    return sum(r)\n", 5L, "int 10"),
  ("SortedOfIt", "def f(n: int) -> int:\n    r = range(n, 0, -1)\n    ys = sorted(r)\n    return len(ys) * 100 + ys[0] * 10 + ys[-1]\n", 4L, "int 414"),
  ("MinMaxOfIt", "def f(n: int) -> int:\n    r = range(2, n)\n    return min(r) * 10 + max(r)\n", 7L, "int 26"),
  ("EqualEmpty", "def f(n: int) -> bool:\n    return range(0) == range(n, n)\n", 2L, "bool True"),
  ("EqualSameValues", "def f(n: int) -> bool:\n    return range(0, 3, 2) == range(0, n, 2)\n", 4L, "bool True"),
  ("EqualOneValue", "def f(n: int) -> bool:\n    return range(n, n + 1, 5) == range(n, n + 2, 7)\n", 3L, "bool True"),
  ("NotEqualStart", "def f(n: int) -> bool:\n    return range(n) == range(1, n)\n", 3L, "bool False"),
  ("NotEqualLength", "def f(n: int) -> bool:\n    return range(n) != range(n + 1)\n", 3L, "bool True"),
  ("NotEqualStep", "def f(n: int) -> bool:\n    return range(0, 10, 2) == range(0, 10, n)\n", 3L, "bool False"),
  ("RangeIsNoList", "def f(n: int) -> bool:\n    return range(n) == [0, 1, 2]\n", 3L, "bool False"),
  ("ListIsNoRange", "def f(n: int) -> bool:\n    return [0, 1, 2] != range(n)\n", 3L, "bool True"),
  ("HintedAsAList", "def f(n: int) -> int:\n    xs: list[int] = range(n)\n    return xs[2] * 10 + len(xs)\n", 3L, "int 23"),
  ("ReturnedAsAList", "def g() -> list[int]:\n    return range(4, 9)\n\ndef f(n: int) -> int:\n    return g()[2] + n\n", 0L, "int 6"),
  ("AListOfRanges", "def f(n: int) -> int:\n    xs = [range(n), range(4, 9, 2)]\n    return xs[1][2] * 100 + len(xs[1]) * 10 + len(xs)\n", 3L, "int 832"),
  ("AListOfItIsACopy", "def f(n: int) -> int:\n    r = range(4, 9)\n    xs = list(r)\n    xs.append(n)\n    return len(r) * 10 + len(xs)\n", 1L, "int 56"),
  ("ExtendedBy", "def f(n: int) -> int:\n    xs = [1, 2]\n    xs.extend(range(n))\n    return len(xs) * 10 + xs[-1]\n", 3L, "int 52"),
  ("TruthOfEmpty", "def f(n: int) -> int:\n    r = range(n, n)\n    return 1 if r else 0\n", 3L, "int 0"),
  ("TruthOfOneValue", "def f(n: int) -> int:\n    r = range(n, n + 1)\n    return 1 if r else 0\n", 3L, "int 1"),
  ("TruthOfDescendingEmpty", "def f(n: int) -> int:\n    return 1 if range(0, n) else 0\n", -1L, "int 0"),
  ("TruthBeyondMaxsize", "def f(n: int) -> int:\n    return 1 if range(-n, 2 ** 63) else 0\n", 1L, "int 1"),
  ("NotOfARange", "def f(n: int) -> int:\n    r = range(0, n, -1)\n    return 1 if not r else 0\n", 5L, "int 1"),
  ("TruthInWhile", "def f(n: int) -> int:\n    r = range(n)\n    k = 0\n    while r:\n        k = k * 10 + len(r)\n        r = r[1:]\n    return k\n", 3L, "int 321")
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
    var work = Directory.CreateTempSubdirectory("polypiler-range-").FullName;
    try {
      File.WriteAllText(Path.Combine(work, "range" + profile.Extension), text);
      File.WriteAllText(Path.Combine(work, "run.mjs"), $"const m = await import(\"./range{profile.Extension}\");\nconsole.log(String(m.f({argument}n)));\n");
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

  /// <summary>print writes a range as its str, as CPython 3.14 prints it; the fields it is held as never show.</summary>
  [Test, Category("EndToEnd")]
  public void PrintedOnNode_ARangeIsItsText() {
    const string source = "def f(n: int) -> int:\n    r = range(0, n, 2)\n    print(range(n))\n    print(r, 'x', range(n, 0, -1))\n    return 0\n";
    var profile = JavaScriptProfile.Parse("es2022", "esm");
    var text = LegalizedJavaScript.Emit(PythonSnippet.Module(source), profile).Single().Content;
    var work = Directory.CreateTempSubdirectory("polypiler-range-").FullName;
    try {
      File.WriteAllText(Path.Combine(work, "range" + profile.Extension), text);
      File.WriteAllText(Path.Combine(work, "run.mjs"), $"const m = await import(\"./range{profile.Extension}\");\nm.f(3n);\n");
      var start = new ProcessStartInfo("node", ["run.mjs"]) { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
      using var process = Process.Start(start)!;
      var output = process.StandardOutput.ReadToEnd();
      var error = process.StandardError.ReadToEnd();
      process.WaitForExit();
      Assert.That(process.ExitCode, Is.Zero, error + text);
      Assert.That(output.Replace("\r\n", "\n"), Is.EqualTo("range(0, 3)\nrange(0, 3, 2) x range(3, 0, -1)\n"), text);
    } finally {
      Directory.Delete(work, true);
    }
  }

  /// <summary>What lies outside: an element of another type in a range, a store into one, next of one.</summary>
  [TestCase("    return 1 if 2.0 in range(n) else 0\n", "sequence operation 'in of the types float and range'")]
  [TestCase("    r = range(n)\n    r[0] = 1\n    return 0\n", "assignment to an element of a value of the type range, which raises TypeError")]
  [TestCase("    return range(n)[1.5]\n", "an index of the type float, which raises TypeError")]
  [TestCase("    return len(range(n)[::1.5])\n", "a slice bound of the type float, which raises TypeError")]
  [TestCase("    return next(range(n))\n", "next of a value of the type range, which is no iterator")]
  [TestCase("    return len(tuple(range(n)))\n", "tuple of a value of the type range, whose length is not known")]
  [TestCase("    xs = [1]\n    xs = range(n)\n    return len(xs)\n", "'f.xs' holds values of the types list[int] and range")]
  [TestCase("    r = range(n)\n    r.append(3)\n    return len(r)\n", "sequence operation 'append' of a value of the type range")]
  [TestCase("    return len(range(n) + [1])\n", "+ of the types range and list[int], which raises TypeError")]
  [TestCase("    return len(range(n) * 2)\n", "* of the types range and int, which raises TypeError")]
  [TestCase("    return 1 if range(n) < range(2) else 0\n", "sequence operation '< of the types range and range'")]
  public void FormsOutsideTheSubset_AreRefused(string body, string diagnostic)
    => Assert.That(PythonSnippet.Refusals("def f(n: int) -> int:\n" + body), Has.Some.Contains(diagnostic));

  /// <summary>A range never passes for a list: a parameter both reach has no one type yet (#2170), and a list[int] parameter, a declared contract, takes no range.</summary>
  [TestCase("def g(xs):\n    return len(xs)\n\ndef f(n: int) -> int:\n    return g([1, 2]) * 10 + g(range(n))\n", "'g.xs' holds values of the types list[int] and range")]
  [TestCase("def g(xs: list[int]) -> int:\n    return len(xs)\n\ndef f(n: int) -> int:\n    return g(range(n))\n", "'g(range(n))' gives a value of the type range where one of the type list[int] is held")]
  public void ARangeWhereAListIsHeld_IsRefused(string source, string diagnostic)
    => Assert.That(PythonSnippet.Refusals(source), Has.Some.Contains(diagnostic));

}
