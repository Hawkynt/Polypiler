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
/// #780: a tuple of any length whose items have one type, <c>tuple[T, ...]</c> - hinted, made by
/// <c>tuple()</c> of an iterable or by a slice whose bounds are known only when it runs - read as a
/// tuple and never passing for a list. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonTupleOfAnyLengthTests {

  private static readonly (string Name, string Source, long Argument, string Expected)[] Cases = [
  ("HintedParameter", "def g(t: tuple[int, ...]) -> int:\n    return len(t) * 100 + t[0] * 10 + t[-1]\n\ndef f(n: int) -> int:\n    return g((n, 2, 3))\n", 4L, "int 343"),
  ("HintedOneItem", "def g(t: tuple[int, ...]) -> int:\n    return len(t) * 100 + t[0] * 10 + t[-1]\n\ndef f(n: int) -> int:\n    return g((n,))\n", 4L, "int 144"),
  ("SliceByAName", "def f(n: int) -> int:\n    t = (n, 2, 3, 4)\n    s = t[n - 3:]\n    return len(s) * 100 + s[0] * 10 + s[-1]\n", 4L, "int 324"),
  ("SliceByANameToEmpty", "def f(n: int) -> int:\n    t = (n, 2, 3)\n    return len(t[n:])\n", 4L, "int 0"),
  ("SliceByANameReversed", "def f(n: int) -> int:\n    t = (1, 2, 3, n)\n    s = t[::n - 5]\n    return s[0] * 1000 + s[1] * 100 + s[2] * 10 + s[3]\n", 4L, "int 4321"),
  ("SliceOfAnyLength", "def g(t: tuple[int, ...]) -> int:\n    return len(t) * 100 + t[0] * 10 + t[-1]\n\ndef f(n: int) -> int:\n    t = tuple(range(n))\n    return g(t[1:n - 1])\n", 6L, "int 414"),
  ("IndexFromTheEnd", "def f(n: int) -> int:\n    t = tuple([n, 5, 6])\n    return t[-1] * 10 + t[-3]\n", 4L, "int 64"),
  ("IndexOutside", "def f(n: int) -> int:\n    t = tuple([n, 5])\n    return t[2]\n", 4L, "raise IndexError"),
  ("IndexOutsideText", "def f(n: int) -> str:\n    t = tuple([n, 5])\n    try:\n        return str(t[-3])\n    except IndexError as e:\n        return str(e)\n", 4L, "String tuple index out of range"),
  ("Iterated", "def f(n: int) -> int:\n    t = tuple([n, 5, 6])\n    k = 0\n    for x in t:\n        k = k * 10 + x\n    for x in t:\n        k = k * 10 + x\n    return k\n", 4L, "int 456456"),
  ("In", "def f(n: int) -> int:\n    t = tuple([n, 5, 6])\n    return (1 if 5 in t else 0) * 10 + (1 if 7 in t else 0)\n", 4L, "int 10"),
  ("Truth", "def f(n: int) -> int:\n    e = tuple([x for x in [n] if x > 9])\n    t = tuple([n])\n    return (1 if e else 0) * 10 + (1 if t else 0)\n", 4L, "int 1"),
  ("EqualOfAnyLength", "def f(n: int) -> bool:\n    return tuple([n, 2]) == tuple([n, 2]) and tuple([n]) != tuple([n, n])\n", 4L, "bool True"),
  ("EqualToAFixedTuple", "def f(n: int) -> bool:\n    return tuple([n, 2]) == (n, 2)\n", 4L, "bool True"),
  ("FixedEqualToAnyLength", "def f(n: int) -> bool:\n    return (n, 3) == tuple([n, 2])\n", 4L, "bool False"),
  ("OfAList", "def f(n: int) -> int:\n    xs = [n, 2]\n    t = tuple(xs)\n    xs.append(9)\n    return len(t) * 10 + len(xs)\n", 4L, "int 23"),
  ("OfARange", "def f(n: int) -> int:\n    t = tuple(range(1, n))\n    return len(t) * 10 + t[-1]\n", 4L, "int 33"),
  ("OfAGenerator", "def f(n: int) -> int:\n    t = tuple(x * x for x in range(n))\n    return sum(t)\n", 4L, "int 14"),
  ("OfAStr", "def f(n: int) -> str:\n    t = tuple('ab' * n)\n    return t[1] + t[-2] + str(len(t))\n", 2L, "String ba4"),
  ("BuiltinsOverIt", "def f(n: int) -> int:\n    t = tuple([n, 9, 1])\n    return min(t) * 100 + max(t) * 10 + len(sorted(t))\n", 4L, "int 193"),
  ("Returned", "def g(n: int) -> tuple[int, ...]:\n    return tuple(range(n))\n\ndef f(n: int) -> int:\n    t = g(n)\n    return len(t) * 10 + t[-1]\n", 4L, "int 43"),
  ("ReturnedFixed", "def g(n: int) -> tuple[int, ...]:\n    return (n, n)\n\ndef f(n: int) -> int:\n    t = g(n)\n    return len(t) * 10 + t[-1]\n", 4L, "int 24"),
  ("JoinedInAName", "def f(n: int) -> int:\n    t = (1, 2, 3)\n    if n > 3:\n        t = tuple(range(n))\n    return len(t)\n", 5L, "int 5"),
  ("BigItems", "def f(n: int) -> int:\n    t = tuple([2 ** 70, n])\n    return t[0] // 2 ** 60 + t[1]\n", 4L, "int 1028"),
  ("Unpacked", "def f(n: int) -> int:\n    a, b = tuple([n, 7])\n    return a * 10 + b\n", 4L, "int 47"),
  ("UnpackedFromASlice", "def f(n: int) -> int:\n    t = (1, 2, 3, n)\n    a, b = t[n - 2:]\n    return a * 10 + b\n", 4L, "int 34"),
  ("UnpackTooFew", "def f(n: int) -> str:\n    try:\n        a, b = tuple([n])\n        return 'no'\n    except ValueError as e:\n        return str(e)\n", 4L, "String not enough values to unpack (expected 2, got 1)"),
  ("UnpackTooMany", "def f(n: int) -> str:\n    try:\n        a, b = tuple(range(n))\n        return 'no'\n    except ValueError as e:\n        return str(e)\n", 3L, "String too many values to unpack (expected 2, got 3)"),
  ("UnpackNone", "def f(n: int) -> str:\n    try:\n        a, b = tuple(range(n))\n        return 'no'\n    except ValueError as e:\n        return str(e)\n", 0L, "String not enough values to unpack (expected 2, got 0)"),
  ("UnpackRaises", "def f(n: int) -> int:\n    a, b, c = tuple([n])\n    return a\n", 4L, "raise ValueError"),
  ("Text", "def f(n: int) -> str:\n    return str(tuple([n, 2, 3]))\n", 1L, "String (1, 2, 3)"),
  ("TextEmpty", "def f(n: int) -> str:\n    return str(tuple([x for x in [n] if x > 9]))\n", 1L, "String ()"),
  ("TextOneItem", "def f(n: int) -> str:\n    return repr(tuple([n]))\n", 1L, "String (1,)"),
  ("TextOfStrs", "def f(n: int) -> str:\n    return str(tuple(['a', \"b'c\"] * n))\n", 1L, "String ('a', \"b'c\")"),
  ("TextOfFloats", "def f(n: int) -> str:\n    return f'{tuple([n / 2, 1e20])}'\n", 1L, "String (0.5, 1e+20)"),
  ("TextOfBools", "def f(n: int) -> str:\n    return str(tuple([n > 0]))\n", 1L, "String (True,)"),
  ("TextOfASlice", "def f(n: int) -> str:\n    t = (n, 2, 3)\n    return str(t[n:])\n", 1L, "String (2, 3)"),
  ("FixedOfStrsWhereAnyLengthIsHeld", "def g(t: tuple[str, ...]) -> str:\n    return t[-1] + str(len(t))\n\ndef f(n: int) -> str:\n    return g(('a', 'b' * n))\n", 2L, "String bb2"),
  ("EqualToAFixedTupleOfStrs", "def f(n: int) -> bool:\n    return tuple(['a' * n]) == ('aa',)\n", 2L, "bool True"),
  ("RangeEqualToAnyLength", "def f(n: int) -> bool:\n    return range(n) == tuple(range(n))\n", 3L, "bool False"),
  ("SliceStepZero", "def f(n: int) -> str:\n    t = tuple([n, 2])\n    try:\n        return str(len(t[::n - n]))\n    except ValueError as e:\n        return str(e)\n", 4L, "String slice step cannot be zero")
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
    var work = Directory.CreateTempSubdirectory("polypiler-tuple-of-").FullName;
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

  /// <summary>print writes a tuple of any length as its str, as CPython 3.14 prints it.</summary>
  [Test, Category("EndToEnd")]
  public void PrintedOnNode_ATupleIsItsText() {
    const string source = "def f(n: int) -> int:\n    print(tuple(range(n)))\n    print(tuple([n]), tuple([x for x in [n] if x > 9]), tuple(['a']))\n    return 0\n";
    var profile = JavaScriptProfile.Parse("es2022", "esm");
    var text = LegalizedJavaScript.Emit(PythonSnippet.Module(source), profile).Single().Content;
    var work = Directory.CreateTempSubdirectory("polypiler-tuple-of-").FullName;
    try {
      File.WriteAllText(Path.Combine(work, "tuple" + profile.Extension), text);
      File.WriteAllText(Path.Combine(work, "run.mjs"), $"const m = await import(\"./tuple{profile.Extension}\");\nm.f(3n);\n");
      var start = new ProcessStartInfo("node", ["run.mjs"]) { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
      using var process = Process.Start(start)!;
      var output = process.StandardOutput.ReadToEnd();
      var error = process.StandardError.ReadToEnd();
      process.WaitForExit();
      Assert.That(process.ExitCode, Is.Zero, error + text);
      Assert.That(output.Replace("\r\n", "\n"), Is.EqualTo("(0, 1, 2)\n(3,) () ('a',)\n"), text);
    } finally {
      Directory.Delete(work, true);
    }
  }

  /// <summary>What a tuple of any length is not: a list to change or join with; and what is refused around it: a starred target, a tuple of items of several types sliced by run-time bounds.</summary>
  [TestCase("    t = tuple([n])\n    t.append(1)\n    return 0\n", "sequence operation 'append' of a value of the type tuple[int, ...]")]
  [TestCase("    t = tuple([n])\n    t[0] = 1\n    return 0\n", "assignment to an element of a value of the type tuple[int, ...], which raises TypeError")]
  [TestCase("    t = tuple([n])\n    xs = [1]\n    xs = t\n    return 0\n", "'f.xs' holds values of the types list[int] and tuple[int, ...]")]
  [TestCase("    a, *rest = tuple([n, 1])\n    return a\n", "starred assignment target")]
  [TestCase("    t = (n, 2.5)\n    return len(t[n:])\n", "slice form 't[n:]' of a tuple of the types int, float is not supported: its bounds are not known at compile time")]
  public void FormsOutsideTheSubset_AreRefused(string body, string diagnostic)
    => Assert.That(PythonSnippet.Refusals("def f(n: int) -> int:\n" + body), Has.Some.Contains(diagnostic));

  /// <summary>A list where a tuple of any length is declared is refused: the hint is a contract.</summary>
  [Test]
  public void AListWhereATupleOfAnyLengthIsDeclared_IsRefused()
    => Assert.That(PythonSnippet.Refusals("def g(t: tuple[int, ...]) -> int:\n    return len(t)\n\ndef f(n: int) -> int:\n    return g([n])\n"),
      Has.Some.Contains("gives a value of the type list[int] where one of the type tuple[int, ...] is held"));

}
