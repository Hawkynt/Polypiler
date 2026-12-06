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
/// #1985: a place the type fixpoint cannot prove to hold one type is a variant computed by Python's semantics, never a refusal: parameters, results, attributes, module variables, captured variables and the operands short-circuit operators give. Every expected value is what CPython 3.14 gives.
/// </summary>
[TestFixture]
public sealed class PythonVariantPlaceTests {

  private static readonly (string Name, string Source, long Argument, string Expected)[] Cases = [
  ("ParameterOfTwoKindsInt", "def scale(v):\n    return v * 2\n\n\ndef f(n: int) -> str:\n    x = n if n > 2 else 'k'\n    return str(scale(x))\n", 3L, "String 6"),
  ("ParameterOfTwoKindsStr", "def scale(v):\n    return v * 2\n\n\ndef f(n: int) -> str:\n    x = n if n > 2 else 'k'\n    return str(scale(x))\n", 1L, "String kk"),
  ("ResultOfTwoKindsInt", "def pick(n: int):\n    if n > 2:\n        return n\n    return 'small'\n\n\ndef f(n: int) -> str:\n    return repr(pick(n))\n", 5L, "String 5"),
  ("ResultOfTwoKindsStr", "def pick(n: int):\n    if n > 2:\n        return n\n    return 'small'\n\n\ndef f(n: int) -> str:\n    return repr(pick(n))\n", 1L, "String 'small'"),
  ("AttributeOfTwoKindsInt", "class Box:\n    def __init__(self, n: int):\n        self.v = n\n        if n < 2:\n            self.v = 'low'\n\n\ndef f(n: int) -> str:\n    return repr(Box(n).v)\n", 4L, "String 4"),
  ("AttributeOfTwoKindsStr", "class Box:\n    def __init__(self, n: int):\n        self.v = n\n        if n < 2:\n            self.v = 'low'\n\n\ndef f(n: int) -> str:\n    return repr(Box(n).v)\n", 1L, "String 'low'"),
  ("ModuleVariableOfTwoKindsInt", "state = 0\n\n\ndef bump(n: int) -> None:\n    global state\n    if n > 2:\n        state = n\n    else:\n        state = 'none'\n\n\ndef f(n: int) -> str:\n    bump(n)\n    return repr(state)\n", 3L, "String 3"),
  ("ModuleVariableOfTwoKindsStr", "state = 0\n\n\ndef bump(n: int) -> None:\n    global state\n    if n > 2:\n        state = n\n    else:\n        state = 'none'\n\n\ndef f(n: int) -> str:\n    bump(n)\n    return repr(state)\n", 0L, "String 'none'"),
  ("UncalledParameter", "def twice(v):\n    return v + v\n\n\ndef f(n: int) -> str:\n    return str(n)\n", 7L, "String 7"),
  ("TypeErrorThroughVariants", "def add(a, b):\n    return a + b\n\n\ndef g(n: int) -> str:\n    x = n if n > 2 else 'k'\n    return repr(add(x, 1))\n\n\ndef f(n: int) -> str:\n    try:\n        return g(n)\n    except TypeError:\n        return 'TypeError'\n", 1L, "String TypeError"),
  ("NoTypeErrorThroughVariants", "def add(a, b):\n    return a + b\n\n\ndef g(n: int) -> str:\n    x = n if n > 2 else 'k'\n    return repr(add(x, 1))\n\n\ndef f(n: int) -> str:\n    try:\n        return g(n)\n    except TypeError:\n        return 'TypeError'\n", 3L, "String 4"),
  ("NonlocalRebindsToAStr", "def f(n: int) -> str:\n    v = n\n\n    def mark() -> None:\n        nonlocal v\n        if n < 2:\n            v = 'low'\n\n    mark()\n    return repr(v)\n", 1L, "String 'low'"),
  ("NonlocalKeepsTheInt", "def f(n: int) -> str:\n    v = n\n\n    def mark() -> None:\n        nonlocal v\n        if n < 2:\n            v = 'low'\n\n    mark()\n    return repr(v)\n", 5L, "String 5"),
  ("CapturedVariantInt", "def f(n: int) -> str:\n    v = n if n > 2 else 'k'\n\n    def get():\n        return v\n\n    return repr(get())\n", 4L, "String 4"),
  ("CapturedVariantStr", "def f(n: int) -> str:\n    v = n if n > 2 else 'k'\n\n    def get():\n        return v\n\n    return repr(get())\n", 0L, "String 'k'"),
  ("AndGivesTheBool", "def f(n: int) -> str:\n    v = n > 2 and n * 2\n    return repr(v)\n", 1L, "String False"),
  ("AndGivesTheInt", "def f(n: int) -> str:\n    v = n > 2 and n * 2\n    return repr(v)\n", 3L, "String 6"),
  ("OrGivesTheStr", "def f(n: int) -> str:\n    s = 'ab' if n > 1 else ''\n    v = s or n\n    return repr(v)\n", 2L, "String 'ab'"),
  ("OrGivesTheInt", "def f(n: int) -> str:\n    s = 'ab' if n > 1 else ''\n    v = s or n\n    return repr(v)\n", 0L, "String 0"),
  ("OrOfAnOptionalAndAStrNone", "def pick(n: int) -> int | None:\n    return n if n > 2 else None\n\n\ndef f(n: int) -> str:\n    return repr(pick(n) or 'none')\n", 1L, "String 'none'"),
  ("OrOfAnOptionalAndAStrValue", "def pick(n: int) -> int | None:\n    return n if n > 2 else None\n\n\ndef f(n: int) -> str:\n    return repr(pick(n) or 'none')\n", 3L, "String 3"),
  ("ConditionalGivesTheBool", "def f(n: int) -> str:\n    v = True if n > 2 else n * 2\n    return repr(v)\n", 3L, "String True"),
  ("ConditionalGivesTheInt", "def f(n: int) -> str:\n    v = True if n > 2 else n * 2\n    return repr(v)\n", 1L, "String 2"),
  ("ConditionalGivesTheInt2", "def f(n: int) -> str:\n    return repr(n if n > 2 else 0.5)\n", 3L, "String 3"),
  ("ConditionalGivesTheFloat", "def f(n: int) -> str:\n    return repr(n if n > 2 else 0.5)\n", 1L, "String 0.5"),
  ("ModuleVariablesOfEveryKindKept", "a = 1\nb = True\nc = 0.5\nd = 'x'\ne = 100000000000000000000\nbig = 100000000000000000000\nratio = 1\nflag = True\n\n\ndef turn(n: int) -> None:\n    global a, b, c, d, e, big, ratio, flag\n    if n > 2:\n        a = 'many'\n        b = 'yes'\n        c = 'half'\n        d = n * 2\n        e = 'z'\n        big = 0.25\n        ratio = 0.5\n        flag = 0.25\n\n\ndef f(n: int) -> str:\n    turn(n)\n    return repr(a) + repr(b) + repr(c) + repr(d) + repr(e) + repr(big > 1) + repr(ratio > 0.75) + repr(flag > 0.5)\n", 1L, "String 1True0.5'x'100000000000000000000TrueTrueTrue"),
  ("ModuleVariablesOfEveryKindTurned", "a = 1\nb = True\nc = 0.5\nd = 'x'\ne = 100000000000000000000\nbig = 100000000000000000000\nratio = 1\nflag = True\n\n\ndef turn(n: int) -> None:\n    global a, b, c, d, e, big, ratio, flag\n    if n > 2:\n        a = 'many'\n        b = 'yes'\n        c = 'half'\n        d = n * 2\n        e = 'z'\n        big = 0.25\n        ratio = 0.5\n        flag = 0.25\n\n\ndef f(n: int) -> str:\n    turn(n)\n    return repr(a) + repr(b) + repr(c) + repr(d) + repr(e) + repr(big > 1) + repr(ratio > 0.75) + repr(flag > 0.5)\n", 3L, "String 'many''yes''half'6'z'FalseFalseFalse"),
  ("ProvenPlaceStaysInt", "def f(n: int) -> str:\n    x = n * 2\n    return repr(x + 1)\n", 2L, "String 5")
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
    var work = Directory.CreateTempSubdirectory("polypiler-variant-place-").FullName;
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

  /// <summary>Operands no type holds together are still refused, naming the expression.</summary>
  [TestCase("def f(n: int) -> int:\n    return len(n or [1] or 2)\n", "gives values of types no type of the import holds both of")]
  [TestCase("def f(n: int) -> int:\n    return len([1] if n else 2)\n", "gives values of types no type of the import holds both of")]
  [TestCase("from enum import Enum\n\n\nclass E(Enum):\n    A = 1\n    B = 2\n\n\nG = E.A\n\n\ndef f(n: int) -> int:\n    global G\n    G = E.B\n    return n\n", "a variable functions assign through global starts as a number, a truth value, a str or None")]
  public void BeyondTheSubset_IsRefused(string source, string named)
    => Assert.That(PythonSnippet.Refusals(source), Has.Some.Contains(named).And.None.Contains("PLY0001"));

}
